//! Run as a native main-thread executable inside an iOS Simulator (see README).
// Test code: unwrap on known-good fixtures and small literal casts.
#![allow(
    clippy::cast_possible_truncation,
    clippy::cast_possible_wrap,
    clippy::cast_sign_loss,
    clippy::unwrap_used
)]
#[cfg(target_os = "ios")]
#[path = "common/batch.rs"]
mod batch;

#[cfg(not(target_os = "ios"))]
fn main() {
    eprintln!("This smoke test requires an iOS Simulator target.");
}
#[cfg(target_os = "ios")]
fn main() {
    ios::run();
}

#[cfg(target_os = "ios")]
mod ios {
    use core::{
        platform::ios::{NativeMeasurer, NativeRegistry},
        Engine,
    };
    use objc2::{
        rc::{autoreleasepool, Weak},
        MainThreadMarker, MainThreadOnly,
    };
    use objc2_core_foundation::CGRect;
    use objc2_ui_kit::{UIButton, UIControlState, UILabel, UIScrollView, UIView};

    use crate::batch::Batch;

    fn check_press(button: &UIButton) {
        unsafe extern "C" {
            fn dotnative_poll_event(buffer: *mut u8, capacity: usize) -> usize;
        }
        let mut bytes = [0_u8; 4096];
        for highlighted in [true, false] {
            button.setHighlighted(highlighted);
            button.setHighlighted(highlighted);
            assert_eq!(button.isHighlighted(), highlighted);
            // SAFETY: the array is writable for the supplied capacity.
            let len = unsafe { dotnative_poll_event(bytes.as_mut_ptr(), bytes.len()) };
            assert_eq!(len, 16);
            assert_eq!(&bytes[..4], &3_u32.to_le_bytes());
            assert_eq!(&bytes[4..8], &7_u32.to_le_bytes());
            assert_eq!(&bytes[8..12], &f32::from(highlighted).to_le_bytes());
            // SAFETY: same buffer as above. Repeated states produce no extra event.
            assert_eq!(
                unsafe { dotnative_poll_event(bytes.as_mut_ptr(), bytes.len()) },
                0
            );
        }
    }

    /// Smoke-specific record on top of the shared writer.
    impl Batch {
        fn style(&mut self, id: u32, padding: f32) -> &mut Self {
            let mut p = id.to_le_bytes().to_vec();
            p.extend(padding.to_le_bytes());
            p.extend([255, 0, 0, 128]);
            p.extend(8f32.to_le_bytes());
            p.extend([0, 0, 0, 255]);
            p.extend(17f32.to_le_bytes());
            self.op(3, &p)
        }
    }
    pub fn run() {
        let mtm = MainThreadMarker::new().expect("main thread");
        let weak = autoreleasepool(|_| {
            let host = UIView::initWithFrame(UIView::alloc(mtm), CGRect::ZERO);
            let mut registry = NativeRegistry::new(host.clone(), mtm);
            let mut engine = Engine::new(Box::new(NativeMeasurer::new(mtm, host.clone())));
            let text = "Native multiline text wraps using UIKit metrics. Živeli! 🙂";
            let b = Batch::default()
                .viewport(320., 800.)
                .create(1, 1)
                .style(1, 10.)
                .create(2, 2)
                .style(2, 6.)
                .text(2, text)
                .create(3, 3)
                .style(3, 8.)
                .text(3, "Tap 🙂")
                .children(1, &[2, 3])
                .root(1)
                .finish(1);
            engine.flush(&b).unwrap();
            registry.sync(&engine).unwrap();
            assert_eq!(registry.len(), 3);
            let label = registry.view(2).unwrap().downcast_ref::<UILabel>().unwrap();
            assert_eq!(label.text().unwrap().to_string(), text);
            assert_eq!(label.layer().cornerRadius(), 8.);
            assert!(label.layer().masksToBounds());
            assert!(label.backgroundColor().is_some());
            assert_eq!(label.frame().size.width, 300.);
            let tall = label.frame().size.height;
            assert!(tall > 12.);
            let label_rect = label.textRectForBounds_limitedToNumberOfLines(label.bounds(), 0);
            assert!(label_rect.size.height > 12.);
            let button = registry
                .view(3)
                .unwrap()
                .downcast_ref::<UIButton>()
                .unwrap();
            assert_eq!(
                button
                    .attributedTitleForState(UIControlState::Normal)
                    .unwrap()
                    .string()
                    .to_string(),
                "Tap 🙂"
            );
            // UIKit emits transitions. Managed interaction styles own the colors.
            check_press(button);
            // A transparent button must emit the same events.
            let mut transparent = 3u32.to_le_bytes().to_vec();
            transparent.extend(0f32.to_le_bytes());
            transparent.extend([0u8; 4]);
            transparent.extend(0f32.to_le_bytes());
            transparent.extend([0, 0, 0, 255]);
            transparent.extend(17f32.to_le_bytes());
            engine
                .flush(&Batch::default().op(3, &transparent).finish(1))
                .unwrap();
            registry.sync(&engine).unwrap();
            let plain = registry
                .view(3)
                .unwrap()
                .downcast_ref::<UIButton>()
                .unwrap();
            check_press(plain);
            engine
                .flush(
                    &Batch::default()
                        .create(4, 4)
                        .children(1, &[2, 3, 4])
                        .finish(1),
                )
                .unwrap();
            registry.sync(&engine).unwrap();
            assert!(!registry
                .view(4)
                .unwrap()
                .downcast_ref::<UIScrollView>()
                .unwrap()
                .delaysContentTouches());
            engine
                .flush(&Batch::default().children(1, &[2, 3]).delete(4).finish(1))
                .unwrap();
            registry.sync(&engine).unwrap();
            let label_identity = registry.view(2).unwrap() as *const UIView;
            let weak = Weak::new(registry.view(2).unwrap());
            engine
                .flush(
                    &Batch::default()
                        .viewport(130., 800.)
                        .children(1, &[3, 2])
                        .finish(1),
                )
                .unwrap();
            registry.sync(&engine).unwrap();
            assert_eq!(registry.view(2).unwrap() as *const UIView, label_identity);
            assert!(engine.frame(2).unwrap().height > tall as f32);
            assert!(engine.frame(2).unwrap().y > engine.frame(3).unwrap().y);
            // Invalid candidate text must not leak to visible UIKit controls.
            assert!(engine
                .flush(
                    &Batch::default()
                        .text(2, "wrong")
                        .children(1, &[999])
                        .finish(1)
                )
                .is_err());
            assert_eq!(
                registry
                    .view(2)
                    .unwrap()
                    .downcast_ref::<UILabel>()
                    .unwrap()
                    .text()
                    .unwrap()
                    .to_string(),
                text
            );
            engine
                .flush(&Batch::default().text(2, "é\0🙂").finish(1))
                .unwrap();
            registry.sync(&engine).unwrap();
            assert_eq!(
                registry
                    .view(2)
                    .unwrap()
                    .downcast_ref::<UILabel>()
                    .unwrap()
                    .text()
                    .unwrap()
                    .to_string(),
                "é\0🙂"
            );
            engine
                .flush(
                    &Batch::default()
                        .root(0)
                        .delete(2)
                        .delete(3)
                        .delete(1)
                        .finish(1),
                )
                .unwrap();
            registry.sync(&engine).unwrap();
            assert!(registry.is_empty());
            assert_eq!(host.subviews().count(), 0);
            weak
        });
        assert!(
            weak.load().is_none(),
            "Deleted view leaked after autorelease pool drained"
        );
        autoreleasepool(|_| {
            let host = UIView::initWithFrame(UIView::alloc(mtm), CGRect::ZERO);
            core::platform::ios::initialize(host.clone(), mtm).unwrap();
            let b = Batch::default()
                .viewport(200., 800.)
                .create(1, 1)
                .create(2, 2)
                .text(2, "FFI to UIKit")
                .children(1, &[2])
                .root(1)
                .finish(1);
            // SAFETY: `b` is a live, complete command batch and `b.len()` its length; the smoke
            //         runs on the main thread that owns the engine.
            unsafe {
                core::flush_commands(b.as_ptr(), b.len());
            }
            assert_eq!(host.subviews().count(), 1);
            let b = Batch::default().root(0).delete(2).delete(1).finish(1);
            // SAFETY: `b` is a live, complete command batch and `b.len()` its length; the smoke
            //         runs on the main thread that owns the engine.
            unsafe {
                core::flush_commands(b.as_ptr(), b.len());
            }
            assert_eq!(host.subviews().count(), 0);
        });
        println!("PASS UIKit: native measurement, padding, wrapping, styles, keyed reorder, rollback isolation, Unicode/NUL, ARC release, FFI presentation");
    }
}
