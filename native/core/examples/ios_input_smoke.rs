//! cargo build --target aarch64-apple-ios-sim --example ios_input_smoke
//! xcrun simctl spawn booted <absolute path to executable>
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
    eprintln!("Requires iOS Simulator");
}

#[cfg(target_os = "ios")]
fn main() {
    use core::{
        platform::ios::{NativeMeasurer, NativeRegistry},
        Engine,
    };
    use objc2::{msg_send, sel, MainThreadMarker, MainThreadOnly};
    use objc2_core_foundation::{CGPoint, CGRect, CGSize};
    use objc2_foundation::{NSRange, NSString};
    use objc2_ui_kit::{UITextField, UITextView, UIView};
    unsafe extern "C" {
        fn dotnative_poll_event(buffer: *mut u8, capacity: usize) -> usize;
    }
    fn frame(ops: &[(u8, Vec<u8>)]) -> Vec<u8> {
        let mut batch = batch::Batch::default();
        for (kind, payload) in ops {
            batch.op(*kind, payload);
        }
        batch.finish(1)
    }
    fn text(id: u32, value: &str) -> Vec<u8> {
        let mut p = id.to_le_bytes().to_vec();
        p.extend((value.len() as u32).to_le_bytes());
        p.extend(value.as_bytes());
        p
    }
    fn trait_value(view: &UIView, selector: objc2::runtime::Sel) -> isize {
        let send: unsafe extern "C-unwind" fn(*const UIView, objc2::runtime::Sel) -> isize =
            // SAFETY: `objc_msgSend` is cast to the C ABI of `- (NSInteger)selector` (receiver,
            //         selector, NSInteger return), which is the signature of the accessors this
            //         helper is called with.
            unsafe { std::mem::transmute(objc2::ffi::objc_msgSend as *const ()) };
        // SAFETY: `view` is a live UIView on the main thread and `selector` names a zero-argument
        //         accessor returning an NSInteger, matching `send`.
        unsafe { send(view, selector) }
    }
    fn secure(view: &UIView) -> bool {
        let send: unsafe extern "C-unwind" fn(
            *const UIView,
            objc2::runtime::Sel,
        ) -> objc2::runtime::Bool =
            // SAFETY: `objc_msgSend` is cast to the C ABI of `- (BOOL)isSecureTextEntry` (receiver,
            //         selector, BOOL return).
            unsafe { std::mem::transmute(objc2::ffi::objc_msgSend as *const ()) };
        // SAFETY: `view` is a live UIView on the main thread that implements `isSecureTextEntry`
        //         (UITextInputTraits), matching `send`.
        unsafe { send(view, sel!(isSecureTextEntry)).as_bool() }
    }
    fn event(id: u32, value: &str) {
        let mut bytes = [0u8; 4096];
        // SAFETY: `bytes` is a live 4096-byte array, the capacity passed.
        let n = unsafe { dotnative_poll_event(bytes.as_mut_ptr(), bytes.len()) };
        assert_eq!(n, 16 + value.len());
        assert_eq!(u32::from_le_bytes(bytes[..4].try_into().unwrap()), id);
        assert_eq!(u32::from_le_bytes(bytes[4..8].try_into().unwrap()), 9);
        assert_eq!(&bytes[16..n], value.as_bytes());
    }
    let mtm = MainThreadMarker::new().unwrap();
    let host = UIView::initWithFrame(
        UIView::alloc(mtm),
        CGRect::new(CGPoint::ZERO, CGSize::new(390., 844.)),
    );
    let mut engine = Engine::new(Box::new(NativeMeasurer::new(mtm, host.clone())));
    let mut registry = NativeRegistry::new(host, mtm);
    let mut viewport = 390f32.to_le_bytes().to_vec();
    viewport.extend(844f32.to_le_bytes());
    engine
        .flush(&frame(&[
            (1, vec![1, 0, 0, 0, 1]),
            (1, vec![2, 0, 0, 0, 5]),
            (1, vec![3, 0, 0, 0, 5]),
            (2, text(2, "secret🙂")),
            (2, text(3, "first\nsecond")),
            (34, vec![2, 0, 0, 0, 0, 1, 0, 2, 1]),
            (34, vec![3, 0, 0, 0, 0, 4, 1, 0, 6]),
            (4, vec![1, 0, 0, 0, 2, 0, 0, 0, 2, 0, 0, 0, 3, 0, 0, 0]),
            (5, vec![1, 0, 0, 0]),
            (7, viewport),
        ]))
        .unwrap();
    registry.sync(&engine).unwrap();
    {
        let password = registry
            .view(2)
            .unwrap()
            .downcast_ref::<UITextField>()
            .unwrap();
        assert!(secure(password));
        assert_eq!(trait_value(password, sel!(returnKeyType)), 9);
        assert_eq!(password.text().unwrap().to_string(), "secret🙂");
        // This executable has no UIApplication event loop; invoke the registered target selector.
        // SAFETY: `password` is a live UIControl that registered `dotnativeSubmit:` as its action
        //         target; the call stands in for the UIApplication event loop this executable
        //         lacks.
        unsafe {
            let _: () = msg_send![password, dotnativeSubmit: password];
        }
        event(2, "secret🙂");
        let multiline = registry
            .view(3)
            .unwrap()
            .downcast_ref::<UITextView>()
            .unwrap();
        assert_eq!(multiline.text().to_string(), "first\nsecond");
        assert!(multiline.frame().size.height >= 64.);
        // SAFETY: `multiline` is the live DotNative text view, which is its own UITextViewDelegate
        //         and implements `textView:shouldChangeTextInRange:replacementText:`; the range is
        //         inside the text and the string lives for the call.
        let accepted: bool = unsafe {
            msg_send![multiline,textView:multiline, shouldChangeTextInRange:NSRange::new(12,0), replacementText:&*NSString::from_str("\n")]
        };
        assert!(!accepted);
        event(3, "first\nsecond");
    }
    // Controlled text: an older managed echo must not overwrite newer typing
    // (on a secure field UIKit would also wipe the text on the next keystroke).
    for typed in ["secret🙂a", "secret🙂ab"] {
        let field = registry
            .view(2)
            .unwrap()
            .downcast_ref::<UITextField>()
            .unwrap();
        field.setText(Some(&NSString::from_str(typed)));
        // SAFETY: `field` is the live DotNative text field, which implements `dotnativeText:` as
        //         its editing-changed action.
        unsafe {
            let _: () = msg_send![field, dotnativeText: field];
        }
        let mut bytes = [0u8; 256];
        // SAFETY: `bytes` is a live 256-byte array, the capacity passed.
        while unsafe { dotnative_poll_event(bytes.as_mut_ptr(), bytes.len()) } != 0 {}
    }
    for (managed, expected) in [
        ("secret🙂a", "secret🙂ab"),
        ("secret🙂ab", "secret🙂ab"),
        ("secret🙂", "secret🙂"),
    ] {
        engine.flush(&frame(&[(2, text(2, managed))])).unwrap();
        registry.sync(&engine).unwrap();
        let field = registry
            .view(2)
            .unwrap()
            .downcast_ref::<UITextField>()
            .unwrap();
        assert_eq!(
            field.text().unwrap().to_string(),
            expected,
            "managed {managed:?}"
        );
    }
    let identity = registry.view(2).unwrap() as *const UIView;
    engine
        .flush(&frame(&[
            (34, vec![2, 0, 0, 0, 1, 2, 0, 4, 4]),
            (34, vec![3, 0, 0, 0, 0, 0, 0, 0, 6]),
        ]))
        .unwrap();
    registry.sync(&engine).unwrap();
    assert_eq!(identity, registry.view(2).unwrap() as *const UIView);
    let field = registry
        .view(2)
        .unwrap()
        .downcast_ref::<UITextField>()
        .unwrap();
    assert!(!secure(field));
    assert_eq!(trait_value(field, sel!(keyboardType)), 7);
    assert_eq!(trait_value(field, sel!(returnKeyType)), 4);
    assert_eq!(field.text().unwrap().to_string(), "secret🙂");
    let multiline = registry
        .view(3)
        .unwrap()
        .downcast_ref::<UITextView>()
        .unwrap();
    // SAFETY: `multiline` is the live DotNative text view, which is its own UITextViewDelegate and
    //         implements `textView:shouldChangeTextInRange:replacementText:`; the range is inside
    //         the text and the string lives for the call.
    let accepted: bool = unsafe {
        msg_send![multiline,textView:multiline, shouldChangeTextInRange:NSRange::new(12,0), replacementText:&*NSString::from_str("\n")]
    };
    assert!(accepted);
    engine
        .flush(&frame(&[
            (34, vec![2, 0, 0, 0, 0, 0, 0, 0, 4]),
            (27, vec![3, 0, 0, 0, 0]),
        ]))
        .unwrap();
    registry.sync(&engine).unwrap();
    let field = registry
        .view(2)
        .unwrap()
        .downcast_ref::<UITextField>()
        .unwrap();
    assert_eq!(trait_value(field, sel!(keyboardType)), 0);
    assert_eq!(trait_value(field, sel!(returnKeyType)), 0);
    assert!(!registry
        .view(3)
        .unwrap()
        .downcast_ref::<UITextView>()
        .unwrap()
        .isEditable());
    println!("PASS UIKit password, stale echo guard, keyboard/action resets, submit events, multiline newline/send, disabled editor and identity");
}
