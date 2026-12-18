//! Row swipe actions (opcode 62): the pan target and the revealed action panel.
//! All calls below require the main thread, proven by `MainThreadMarker`.
use super::*;
use crate::platform::apple::swipe::{self, SwipeIvars};

define_class!(
    #[unsafe(super(NSObject))]
    #[thread_kind = MainThreadOnly]
    #[name = "DotNativeSwipeActions"]
    #[ivars = SwipeIvars]
    pub(super) struct SwipeTarget;
    impl SwipeTarget {
        #[unsafe(method(pan:))]
        fn pan(&self, recognizer: &UIPanGestureRecognizer) {
            swipe::pan(
                self.ivars(),
                recognizer,
                |view, offset| self.apply(view, offset),
                |view, target| self.animate(view, target),
            );
        }
        #[unsafe(method(close:))]
        fn close(&self, recognizer: &UIGestureRecognizer) {
            if let Some(view) = recognizer.view() {
                self.animate(&view, 0.);
            }
        }
        #[unsafe(method(invoke:))]
        fn invoke(&self, button: &UIButton) {
            swipe::emit_action(self.ivars().id.get(), button.tag() as f32);
            if let Some(view) = button.superview().and_then(|panel| panel.superview()) {
                self.animate(&view, 0.);
            }
        }
        #[unsafe(method(gestureRecognizerShouldBegin:))]
        fn should_begin(&self, recognizer: &UIGestureRecognizer) -> bool {
            swipe::may_begin(self.ivars(), recognizer)
        }
    }
);
impl SwipeTarget {
    /// Shifts the row's content by moving its bounds origin, and places the
    /// revealed actions in the uncovered strip.
    fn apply(&self, view: &UIView, offset: CGFloat) {
        self.ivars().offset.set(offset);
        let mut bounds = view.bounds();
        bounds.origin.x = -offset;
        view.setBounds(bounds);
        let panel = self.ivars().panel.borrow();
        let Some(panel) = panel.as_ref() else { return };
        let actions = self.ivars().actions.borrow();
        let size = (bounds.size.width, bounds.size.height);
        swipe::place_panel(&actions, panel, offset, size, |v| Some(v.tag()));
        if offset != 0. {
            view.bringSubviewToFront(panel);
        }
    }

    fn animate(&self, view: &UIView, offset: CGFloat) {
        let this = self.retain();
        let target = view.retain();
        let block = block2::RcBlock::new(move || this.apply(&target, offset));
        UIView::animateWithDuration_animations(0.22, &block, self.mtm());
    }

    fn configure(&self, view: &UIView, actions: Arc<SwipeActions>, mtm: MainThreadMarker) {
        *self.ivars().actions.borrow_mut() = actions.clone();
        let panel = UIView::initWithFrame(UIView::alloc(mtm), CGRect::ZERO);
        panel.setClipsToBounds(true);
        panel.setHidden(true);
        for (list, base) in [(&actions.leading, 0), (&actions.trailing, g::TRAILING)] {
            for (index, action) in list.iter().enumerate() {
                let button = UIButton::buttonWithType(UIButtonType::System, mtm);
                button.setTitle_forState(
                    Some(&NSString::from_str(&action.title)),
                    UIControlState::Normal,
                );
                button.setTitleColor_forState(
                    Some(&color(action.foreground)),
                    UIControlState::Normal,
                );
                button.setBackgroundColor(Some(&color(action.background)));
                button.setTag((base + index as u32) as isize);
                // SAFETY: `button` is a live UIButton. Its target (`self`) is unretained, but the
                //         target is kept alive by the recognizers installed on the same view and
                //         the panel holding the button is removed whenever those recognizers are
                //         replaced, so the button does not outlive its target. `invoke:` is
                //         implemented by this class.
                unsafe {
                    button.addTarget_action_forControlEvents(
                        Some(self),
                        sel!(invoke:),
                        UIControlEvents::TouchUpInside,
                    );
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
    view: &UIView,
    actions: &Arc<SwipeActions>,
    mtm: MainThreadMarker,
) {
    // Reset any open row (including a recycled one) before replacing actions.
    let mut bounds = view.bounds();
    if bounds.origin.x != 0. {
        bounds.origin.x = 0.;
        view.setBounds(bounds);
    }
    for subview in view.subviews().iter() {
        if subview.tag() == SWIPE_PANEL_TAG {
            subview.removeFromSuperview();
        }
    }
    if let Some(list) = view.gestureRecognizers() {
        for recognizer in list.iter() {
            if recognizer
                .name()
                .is_some_and(|name| name.to_string() == SWIPE_NAME)
            {
                view.removeGestureRecognizer(&recognizer);
            }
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
        panel.setTag(SWIPE_PANEL_TAG);
    }
    view.setUserInteractionEnabled(true);
    let object: &AnyObject = &target;
    for (class, action) in [
        ("UIPanGestureRecognizer", sel!(pan:)),
        ("UITapGestureRecognizer", sel!(close:)),
    ] {
        if let Some(r) = recognizer(class, object, action, true) {
            r.setName(Some(&NSString::from_str(SWIPE_NAME)));
            view.addGestureRecognizer(&r);
        }
    }
}

pub(super) const SWIPE_NAME: &str = "DotNative.swipeActions";
pub(super) const SWIPE_PANEL_TAG: isize = 0x444e5357; // "DNSW"
