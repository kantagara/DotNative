//! UIKit Picker/DatePicker/WebView presentation smoke. Build for the simulator and run:
//! `cargo build --example ios_controls_smoke --target aarch64-apple-ios-sim`
//! `xcrun simctl spawn booted target/aarch64-apple-ios-sim/debug/examples/ios_controls_smoke`
#[cfg(not(target_os = "ios"))]
fn main() {
    eprintln!("This smoke test requires an iOS Simulator target.");
}
#[cfg(target_os = "ios")]
fn main() {
    ios::run();
}

#[cfg(target_os = "ios")]
#[link(name = "WebKit", kind = "framework")]
extern "C" {}

#[cfg(target_os = "ios")]
mod ios {
    use core::{
        platform::ios::{NativeMeasurer, NativeRegistry},
        Engine,
    };
    use objc2::{rc::autoreleasepool, MainThreadMarker, MainThreadOnly};
    use objc2_core_foundation::CGRect;
    use objc2_ui_kit::{UIDatePicker, UIView};

    #[derive(Default)]
    struct Batch {
        data: Vec<u8>,
        count: u32,
    }
    fn s(p: &mut Vec<u8>, v: &str) {
        p.extend((v.len() as u32).to_le_bytes());
        p.extend(v.as_bytes());
    }
    impl Batch {
        fn op(&mut self, code: u8, payload: &[u8]) -> &mut Self {
            self.data.push(code);
            self.data.extend((payload.len() as u32).to_le_bytes());
            self.data.extend(payload);
            self.count += 1;
            self
        }
        fn create(&mut self, id: u32, kind: u8) -> &mut Self {
            let mut p = id.to_le_bytes().to_vec();
            p.push(kind);
            self.op(1, &p)
        }
        fn picker(&mut self, id: u32, selected: i32, style: u8) -> &mut Self {
            let mut p = id.to_le_bytes().to_vec();
            p.extend(selected.to_le_bytes());
            p.push(style);
            p.extend(3u32.to_le_bytes());
            s(&mut p, "Choose");
            for item in ["Small", "Medium", "Extra large"] {
                s(&mut p, item);
            }
            self.op(65, &p)
        }
        fn date(&mut self, id: u32, mode: u8, style: u8, value: i64) -> &mut Self {
            let mut p = id.to_le_bytes().to_vec();
            p.extend([mode, style, 0]);
            p.extend(value.to_le_bytes());
            p.extend([0; 16]);
            self.op(66, &p)
        }
        fn html(&mut self, id: u32) -> &mut Self {
            let mut p = id.to_le_bytes().to_vec();
            p.extend(1u32.to_le_bytes());
            p.push(2);
            s(&mut p, "<p>hi</p>");
            s(&mut p, "");
            self.op(67, &p)
        }
        fn bridge(&mut self, id: u32, name: &str) -> &mut Self {
            let mut p = id.to_le_bytes().to_vec();
            s(&mut p, name);
            self.op(70, &p)
        }
        fn evaluate(&mut self, id: u32) -> &mut Self {
            let mut p = id.to_le_bytes().to_vec();
            p.extend(1u32.to_le_bytes());
            s(&mut p, "1+1");
            self.op(69, &p)
        }
        fn children(&mut self, ids: &[u32]) -> &mut Self {
            let mut p = 1u32.to_le_bytes().to_vec();
            p.extend((ids.len() as u32).to_le_bytes());
            for id in ids {
                p.extend(id.to_le_bytes());
            }
            self.op(4, &p)
        }
        fn delete(&mut self, id: u32) -> &mut Self {
            self.op(6, &id.to_le_bytes())
        }
        fn bytes(&self) -> Vec<u8> {
            let mut b = b"DNTV\x02\x00\x10\x00".to_vec();
            b.extend(((16 + self.data.len()) as u32).to_le_bytes());
            b.extend(self.count.to_le_bytes());
            b.extend(&self.data);
            b
        }
    }

    pub fn run() {
        let mtm = MainThreadMarker::new().expect("main thread");
        autoreleasepool(|_| {
            let host = UIView::initWithFrame(UIView::alloc(mtm), CGRect::ZERO);
            let mut registry = NativeRegistry::new(host.clone(), mtm);
            let mut engine = Engine::new(Box::new(NativeMeasurer::new(mtm, host)));
            let mut first = Batch::default();
            first.op(7, &[0, 0, 0xa0, 0x43, 0, 0, 0x48, 0x44]);
            first
                .create(1, 1)
                .create(2, 18)
                .picker(2, 1, 0)
                .create(3, 18)
                .picker(3, -1, 1)
                .create(4, 19)
                .date(4, 0, 0, 638_396_640_000_000_000)
                .create(5, 19)
                .date(5, 1, 2, 615)
                .create(6, 20)
                .html(6)
                .bridge(6, "host")
                .children(&[2, 3, 4, 5, 6])
                .op(5, &1u32.to_le_bytes());
            engine.flush(&first.bytes()).unwrap();
            registry.sync(&engine).unwrap();
            for id in [2, 3, 4, 5] {
                let frame = engine.frame(id).unwrap();
                assert!(
                    frame.width > 0. && frame.height > 0.,
                    "node {id}: {frame:?}"
                );
                println!("node {id}: {}x{}", frame.width, frame.height);
            }
            let picker = registry.view(2).unwrap();
            assert_eq!(picker.subviews().len(), 1);
            let date = registry
                .view(4)
                .unwrap()
                .downcast_ref::<UIDatePicker>()
                .unwrap();
            assert_eq!(date.date().timeIntervalSince1970(), 1_704_067_200.);
            let web = registry.view(6).unwrap();
            assert!(web.class().name().to_str().unwrap().contains("WKWebView"));
            // Restyle the picker to a wheel, then remove the web view.
            engine
                .flush(&Batch::default().picker(2, 0, 1).evaluate(6).bytes())
                .unwrap();
            registry.sync(&engine).unwrap();
            assert_eq!(engine.take_actions().len(), 1);
            engine
                .flush(&Batch::default().children(&[2, 3, 4, 5]).delete(6).bytes())
                .unwrap();
            registry.sync(&engine).unwrap();
            println!("PASS iOS native controls smoke");
        });
    }
}
