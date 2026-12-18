use super::*;
use crate::platform::apple::swipe::{self, SwipeIvars};

pub(super) static SWIPE_KEY: u8 = 1;
pub(super) static PANEL_KEY: u8 = 2;
pub(super) fn mark_swipe_panel(panel: &NSView) {
    // SAFETY: `panel` is a live NSView; the association uses the process-lifetime `PANEL_KEY` and
    //         OBJC_ASSOCIATION_ASSIGN with the panel itself, which is only ever compared against
    //         null, never dereferenced.
    unsafe {
        objc2::ffi::objc_setAssociatedObject(
            panel as *const NSView as *mut AnyObject,
            &PANEL_KEY as *const u8 as *const std::ffi::c_void,
            panel as *const NSView as *mut AnyObject,
            objc2::ffi::OBJC_ASSOCIATION_ASSIGN,
        );
    }
}
pub(super) fn swipe_panel(view: &NSView) -> bool {
    // SAFETY: `view` is a live reference; `objc_getAssociatedObject` only reads the association for
    //         the process-lifetime `PANEL_KEY` and the result is only compared against null.
    !unsafe {
        objc2::ffi::objc_getAssociatedObject(
            view as *const NSView as *const AnyObject,
            &PANEL_KEY as *const u8 as *const std::ffi::c_void,
        )
    }
    .is_null()
}
pub(super) fn swipe_ours(recognizer: &NSGestureRecognizer) -> bool {
    // SAFETY: `recognizer` is a live reference; `objc_getAssociatedObject` only reads the
    //         association for the process-lifetime `SWIPE_KEY` and the result is only compared
    //         against null.
    !unsafe {
        objc2::ffi::objc_getAssociatedObject(
            recognizer as *const NSGestureRecognizer as *const AnyObject,
            &SWIPE_KEY as *const u8 as *const std::ffi::c_void,
        )
    }
    .is_null()
}
define_class!(
    #[unsafe(super(NSObject))]
    #[thread_kind = MainThreadOnly]
    #[name = "DotNativeMacSwipeActions"]
    #[ivars = SwipeIvars]
    pub(super) struct SwipeTarget;
    impl SwipeTarget {
        #[unsafe(method(pan:))]
        fn pan(&self, recognizer: &NSPanGestureRecognizer) {
            swipe::pan(
                self.ivars(),
                recognizer,
                |view, offset| self.apply(view, offset),
                |view, target| self.apply(view, target),
            );
        }
        #[unsafe(method(close:))]
        fn close(&self, recognizer: &NSGestureRecognizer) {
            if recognizer.state() == NSGestureRecognizerState::Ended {
                if let Some(view) = recognizer.view() {
                    self.apply(&view, 0.);
                }
            }
        }
        #[unsafe(method(invoke:))]
        fn invoke(&self, button: &NSButton) {
            swipe::emit_action(self.ivars().id.get(), button.tag() as f32);
            // SAFETY: `button` is the live NSButton AppKit passed to this action; `superview` is a
            //         plain getter returning an optional live view.
            if let Some(view) = unsafe { button.superview().and_then(|panel| panel.superview()) } {
                self.apply(&view, 0.);
            }
        }
        #[unsafe(method(gestureRecognizerShouldBegin:))]
        fn should_begin(&self, recognizer: &NSGestureRecognizer) -> bool {
            swipe::may_begin(self.ivars(), recognizer)
        }
    }
);
impl SwipeTarget {
    pub(super) fn apply(&self, view: &NSView, offset: CGFloat) {
        self.ivars().offset.set(offset);
        let mut bounds = view.bounds();
        bounds.origin.x = -offset;
        view.setBounds(bounds);
        let panel = self.ivars().panel.borrow();
        let Some(panel) = panel.as_ref() else { return };
        let actions = self.ivars().actions.borrow();
        let size = (bounds.size.width, bounds.size.height);
        swipe::place_panel(&actions, panel, offset, size, |v| {
            v.downcast_ref::<NSButton>().map(|button| button.tag())
        });
        if offset != 0. {
            view.addSubview(panel);
        }
    }

    pub(super) fn configure(
        &self,
        view: &NSView,
        actions: Arc<SwipeActions>,
        mtm: MainThreadMarker,
    ) {
        *self.ivars().actions.borrow_mut() = actions.clone();
        let panel = NSView::initWithFrame(NSView::alloc(mtm), CGRect::ZERO);
        panel.setWantsLayer(true);
        panel.setHidden(true);
        for (list, base) in [(&actions.leading, 0u32), (&actions.trailing, g::TRAILING)] {
            for (index, action) in list.iter().enumerate() {
                let button = NSButton::initWithFrame(NSButton::alloc(mtm), CGRect::ZERO);
                button.setTitle(&NSString::from_str(&action.title));
                button.setBordered(false);
                button.setBezelStyle(NSBezelStyle::FlexiblePush);
                button.setWantsLayer(true);
                if let Some(layer) = button.layer() {
                    layer.setBackgroundColor(Some(&color(action.background).CGColor()));
                }
                button.setContentTintColor(Some(&color(action.foreground)));
                button.setTag((base + index as u32) as isize);
                // SAFETY: `button` is a live NSButton. Its target (`self`) is unretained, but the
                //         target is kept alive by the recognizers installed on the same view and
                //         the panel holding the button is removed whenever those recognizers are
                //         replaced, so the button does not outlive its target. `invoke:` is
                //         implemented by this class.
                unsafe {
                    button.setTarget(Some(self));
                    button.setAction(Some(sel!(invoke:)));
                }
                panel.addSubview(&button);
            }
        }
        view.addSubview(&panel);
        *self.ivars().panel.borrow_mut() = Some(panel);
    }
}
pub(super) fn install_swipe_actions(
    id: u32,
    view: &NSView,
    actions: &Arc<SwipeActions>,
    mtm: MainThreadMarker,
) {
    let mut bounds = view.bounds();
    if bounds.origin.x != 0. {
        bounds.origin.x = 0.;
        view.setBounds(bounds);
    }
    for subview in view.subviews().iter() {
        if swipe_panel(&subview) {
            subview.removeFromSuperview();
        }
    }
    for recognizer in view.gestureRecognizers().iter() {
        if swipe_ours(&recognizer) {
            view.removeGestureRecognizer(&recognizer);
        }
    }
    if actions.is_empty() {
        return;
    }
    // SAFETY: `alloc` runs on the main thread (`mtm`) with all ivars set, and `init` is NSObject's
    //         designated initialiser; it returns the initialised target.
    let target: Retained<SwipeTarget> = unsafe {
        msg_send![
            super(SwipeTarget::alloc(mtm).set_ivars(SwipeIvars::new(id, actions))),
            init
        ]
    };
    target.configure(view, actions.clone(), mtm);
    if let Some(panel) = target.ivars().panel.borrow().as_ref() {
        mark_swipe_panel(panel);
    }
    let object: &AnyObject = &target;
    let add = |class: &std::ffi::CStr, action: Sel| {
        let Some(class) = AnyClass::get(class) else {
            return;
        };
        // SAFETY: `class` is a gesture-recognizer class that responds to `initWithTarget:action:`;
        //         `object` is live and `action` a selector this target implements.
        let recognizer: Retained<NSGestureRecognizer> = unsafe {
            let allocated: Allocated<NSGestureRecognizer> = msg_send![class, alloc];
            msg_send![allocated, initWithTarget: object, action: action]
        };
        // SAFETY: `recognizer` and `object` are live. `setDelegate:` is unretained, so the
        //         association (RETAIN_NONATOMIC, keyed by the process-lifetime `SWIPE_KEY`) keeps
        //         the target alive exactly as long as the recognizer.
        unsafe {
            let _: () = msg_send![&recognizer, setDelegate: object];
            objc2::ffi::objc_setAssociatedObject(
                Retained::as_ptr(&recognizer) as *mut AnyObject,
                &SWIPE_KEY as *const u8 as *const std::ffi::c_void,
                object as *const AnyObject as *mut AnyObject,
                objc2::ffi::OBJC_ASSOCIATION_RETAIN_NONATOMIC,
            );
        }
        view.addGestureRecognizer(&recognizer);
    };
    add(c"NSPanGestureRecognizer", sel!(pan:));
    add(c"NSClickGestureRecognizer", sel!(close:));
}
