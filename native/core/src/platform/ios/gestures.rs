//! UIKit gesture recognizers (opcode 60), UIRefreshControl (61) and row swipe
//! actions (62). Recognizers are stock UIKit classes tagged with the name
//! "DotNative.gesture"; their target/delegate objects are retained through an
//! associated object, so removing a recognizer releases its state.
//! All calls below require the main thread, proven by `MainThreadMarker`.
mod refresh;
mod swipe;
use self::{
    refresh::sync_refresh,
    swipe::{install_swipe_actions, SWIPE_PANEL_TAG},
};
use super::color;
use crate::gestures::{self as g, Gestures, Refresh, SwipeActions};
use crate::{Kind, Node};
use objc2::{
    define_class, msg_send,
    rc::{Allocated, Retained},
    runtime::{AnyClass, AnyObject, NSObject, Sel},
    sel, ClassType, DefinedClass, MainThreadMarker, MainThreadOnly, Message,
};
use objc2_core_foundation::{CGFloat, CGPoint, CGRect, CGSize};
use objc2_foundation::{NSObjectProtocol, NSString, NSUInteger};
use objc2_ui_kit::{
    UIButton, UIButtonType, UIControlEvents, UIControlState, UIGestureRecognizer,
    UIGestureRecognizerState, UIPanGestureRecognizer, UIScrollView, UIView,
};
use std::{
    cell::{Cell, RefCell},
    sync::Arc,
};

const NAME: &str = "DotNative.gesture";
static TARGET_KEY: u8 = 0;

fn retain_target(recognizer: &UIGestureRecognizer, target: &AnyObject) {
    // The recognizer owns its target: removing the recognizer frees it.
    unsafe {
        // SAFETY: both pointers come from live references; the runtime retains `target`
        // (RETAIN_NONATOMIC) for as long as the recognizer lives, and TARGET_KEY is a
        // static whose address is the unique association key.
        objc2::ffi::objc_setAssociatedObject(
            recognizer as *const UIGestureRecognizer as *mut AnyObject,
            &TARGET_KEY as *const u8 as *const std::ffi::c_void,
            target as *const AnyObject as *mut AnyObject,
            objc2::ffi::OBJC_ASSOCIATION_RETAIN_NONATOMIC,
        );
    }
}

fn recognizer(
    class: &str,
    target: &AnyObject,
    action: Sel,
    delegate: bool,
) -> Option<Retained<UIGestureRecognizer>> {
    let name = std::ffi::CString::new(class).ok()?;
    let class = AnyClass::get(&name)?;
    let recognizer: Retained<UIGestureRecognizer> = unsafe {
        let allocated: Allocated<UIGestureRecognizer> = msg_send![class, alloc];
        msg_send![allocated, initWithTarget: target, action: action]
    };
    recognizer.setName(Some(&NSString::from_str(NAME)));
    if delegate {
        unsafe {
            let _: () = msg_send![&recognizer, setDelegate: target];
        }
    }
    retain_target(&recognizer, target);
    Some(recognizer)
}

fn ours(recognizer: &UIGestureRecognizer) -> bool {
    recognizer
        .name()
        .is_some_and(|name| name.to_string() == NAME)
}

fn remove_ours(view: &UIView) {
    if let Some(list) = view.gestureRecognizers() {
        for recognizer in list.iter() {
            if ours(&recognizer) {
                view.removeGestureRecognizer(&recognizer);
            }
        }
    }
}

fn location(recognizer: &UIGestureRecognizer) -> CGPoint {
    let view = recognizer.view();
    recognizer.locationInView(view.as_deref())
}

fn phase(recognizer: &UIGestureRecognizer) -> Option<f32> {
    let state = recognizer.state();
    [
        (UIGestureRecognizerState::Began, g::BEGAN),
        (UIGestureRecognizerState::Changed, g::CHANGED),
        (UIGestureRecognizerState::Ended, g::ENDED),
        (UIGestureRecognizerState::Cancelled, g::CANCELLED),
    ]
    .into_iter()
    .find(|(s, _)| *s == state)
    .map(|(_, v)| v)
}

/// The nearest enclosing scroll view, if any (gesture arena decisions).
fn is_scroll_pan(recognizer: &UIGestureRecognizer) -> bool {
    recognizer
        .view()
        .is_some_and(|view| view.isKindOfClass(UIScrollView::class()))
}

pub(super) struct TargetIvars {
    id: Cell<u32>,
    gestures: Cell<Gestures>,
}
define_class!(
    #[unsafe(super(NSObject))]
    #[thread_kind = MainThreadOnly]
    #[name = "DotNativeGestureTarget"]
    #[ivars = TargetIvars]
    pub(super) struct GestureTarget;
    impl GestureTarget {
        #[unsafe(method(tap:))]
        fn tap(&self, recognizer: &UIGestureRecognizer) {
            if recognizer.state() == UIGestureRecognizerState::Ended {
                let p = location(recognizer);
                let taps = self.ivars().gestures.get().tap_count;
                g::emit(self.ivars().id.get(), g::EVENT_TAP, taps as f32, &[p.x, p.y]);
            }
        }
        #[unsafe(method(longPress:))]
        fn long_press(&self, recognizer: &UIGestureRecognizer) {
            // A moving long press reports Changed; only phases are meaningful.
            if let Some(phase) = phase(recognizer).filter(|p| *p != g::CHANGED) {
                let p = location(recognizer);
                g::emit(self.ivars().id.get(), g::EVENT_LONG_PRESS, phase, &[p.x, p.y]);
            }
        }
        #[unsafe(method(pan:))]
        fn pan(&self, recognizer: &UIPanGestureRecognizer) {
            if let Some(phase) = phase(recognizer) {
                let view = recognizer.view();
                let t = recognizer.translationInView(view.as_deref());
                let v = recognizer.velocityInView(view.as_deref());
                let p = location(recognizer);
                let (t, v) = match self.ivars().gestures.get().pan_axis {
                    1 => (CGPoint::new(t.x, 0.), CGPoint::new(v.x, 0.)),
                    2 => (CGPoint::new(0., t.y), CGPoint::new(0., v.y)),
                    _ => (t, v),
                };
                g::emit(self.ivars().id.get(), g::EVENT_PAN, phase, &[t.x, t.y, v.x, v.y, p.x, p.y]);
            }
        }
        #[unsafe(method(pinch:))]
        fn pinch(&self, recognizer: &UIGestureRecognizer) {
            if let Some(phase) = phase(recognizer) {
                let scale: CGFloat = unsafe { msg_send![recognizer, scale] };
                let velocity: CGFloat = unsafe { msg_send![recognizer, velocity] };
                let p = location(recognizer);
                g::emit(self.ivars().id.get(), g::EVENT_PINCH, phase, &[scale, velocity, p.x, p.y]);
            }
        }
        #[unsafe(method(rotate:))]
        fn rotate(&self, recognizer: &UIGestureRecognizer) {
            if let Some(phase) = phase(recognizer) {
                let rotation: CGFloat = unsafe { msg_send![recognizer, rotation] };
                let velocity: CGFloat = unsafe { msg_send![recognizer, velocity] };
                let p = location(recognizer);
                g::emit(self.ivars().id.get(), g::EVENT_ROTATION, phase, &[rotation, velocity, p.x, p.y]);
            }
        }
        #[unsafe(method(swipe:))]
        fn swipe(&self, recognizer: &UIGestureRecognizer) {
            if recognizer.state() == UIGestureRecognizerState::Ended {
                let direction: NSUInteger = unsafe { msg_send![recognizer, direction] };
                let p = location(recognizer);
                g::emit(self.ivars().id.get(), g::EVENT_SWIPE, direction as f32, &[p.x, p.y]);
            }
        }
        // Gesture arena: an axis-constrained pan only begins when the drag is
        // dominant on its axis, so an enclosing scroll view keeps the other axis.
        #[unsafe(method(gestureRecognizerShouldBegin:))]
        fn should_begin(&self, recognizer: &UIGestureRecognizer) -> bool {
            recognizer.downcast_ref::<UIPanGestureRecognizer>().is_none_or(|pan| {
                let v = pan.velocityInView(pan.view().as_deref());
                match self.ivars().gestures.get().pan_axis {
                    1 => v.x.abs() > v.y.abs(),
                    2 => v.y.abs() > v.x.abs(),
                    _ => true,
                }
            })
        }
        #[unsafe(method(gestureRecognizer:shouldRecognizeSimultaneouslyWithGestureRecognizer:))]
        fn simultaneous(&self, recognizer: &UIGestureRecognizer, other: &UIGestureRecognizer) -> bool {
            // Pinch and rotation of one node combine; a pan opts in to
            // running alongside the enclosing scroll view.
            let name = |r: &UIGestureRecognizer| r.class().name().to_bytes().to_vec();
            let pair = [name(recognizer), name(other)];
            let transform = |n: &Vec<u8>| n == b"UIPinchGestureRecognizer" || n == b"UIRotationGestureRecognizer";
            (ours(other) && transform(&pair[0]) && transform(&pair[1]))
                || (self.ivars().gestures.get().flags & g::SIMULTANEOUS != 0
                    && recognizer.downcast_ref::<UIPanGestureRecognizer>().is_some()
                    && is_scroll_pan(other))
        }
    }
);

fn install(id: u32, view: &UIView, gestures: Gestures, mtm: MainThreadMarker) {
    remove_ours(view);
    if gestures.mask == 0 {
        return;
    }
    // Labels and images ignore touches by default.
    view.setUserInteractionEnabled(true);
    let target: Retained<GestureTarget> = unsafe {
        msg_send![
            super(GestureTarget::alloc(mtm).set_ivars(TargetIvars {
                id: Cell::new(id),
                gestures: Cell::new(gestures),
            })),
            init
        ]
    };
    let target: &AnyObject = &target;
    let add = |class: &str, action: Sel| {
        let r = recognizer(class, target, action, true);
        if let Some(r) = &r {
            view.addGestureRecognizer(r);
        }
        r
    };
    let long_press = gestures
        .has(g::LONG_PRESS)
        .then(|| add("UILongPressGestureRecognizer", sel!(longPress:)))
        .flatten();
    if let Some(r) = &long_press {
        unsafe {
            let _: () = msg_send![r, setMinimumPressDuration: gestures.long_press as f64];
        }
    }
    if gestures.has(g::TAP) {
        if let Some(r) = add("UITapGestureRecognizer", sel!(tap:)) {
            unsafe {
                let _: () =
                    msg_send![&r, setNumberOfTapsRequired: gestures.tap_count as NSUInteger];
            }
        }
    }
    if gestures.has(g::PAN) {
        add("UIPanGestureRecognizer", sel!(pan:));
    }
    if gestures.has(g::PINCH) {
        add("UIPinchGestureRecognizer", sel!(pinch:));
    }
    if gestures.has(g::ROTATION) {
        add("UIRotationGestureRecognizer", sel!(rotate:));
    }
    for bit in [1u8, 2, 4, 8] {
        if gestures.swipe & bit != 0 {
            if let Some(r) = add("UISwipeGestureRecognizer", sel!(swipe:)) {
                // UISwipeGestureRecognizerDirection uses the protocol's bits.
                unsafe {
                    let _: () = msg_send![&r, setDirection: bit as NSUInteger];
                }
            }
        }
    }
}

/// Applies gesture, refresh and swipe-action changes for one committed node.
/// `old` is None for new or recycled views, which are reset completely.
pub(super) fn sync(id: u32, view: &UIView, old: Option<&Node>, node: &Node, mtm: MainThreadMarker) {
    if old.is_none_or(|o| o.gestures != node.gestures) {
        if node.gestures.mask != 0 || old.is_none() {
            install(id, view, node.gestures, mtm);
        } else {
            remove_ours(view);
        }
    }
    if old.is_none_or(|o| o.swipe_actions != node.swipe_actions)
        && (old.is_some()
            || !node.swipe_actions.is_empty()
            || view.bounds().origin.x != 0.
            || view.subviews().iter().any(|s| s.tag() == SWIPE_PANEL_TAG))
    {
        install_swipe_actions(id, view, &node.swipe_actions, mtm);
    }
    if node.kind == Kind::ScrollView
        && old.is_none_or(|o| o.refresh != node.refresh || o.scroll_axis != node.scroll_axis)
    {
        sync_refresh(id, view, node.refresh, mtm);
    }
}
