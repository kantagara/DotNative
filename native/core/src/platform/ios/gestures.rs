//! UIKit gesture recognizers (opcode 60), UIRefreshControl (61) and row swipe
//! actions (62). Recognizers are stock UIKit classes tagged with the name
//! "DotNative.gesture"; their target/delegate objects are retained through an
//! associated object, so removing a recognizer releases its state.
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

pub(super) struct SwipeIvars {
    id: Cell<u32>,
    actions: RefCell<Arc<SwipeActions>>,
    offset: Cell<f64>,
    start: Cell<f64>,
    panel: RefCell<Option<Retained<UIView>>>,
}
define_class!(
    #[unsafe(super(NSObject))]
    #[thread_kind = MainThreadOnly]
    #[name = "DotNativeSwipeActions"]
    #[ivars = SwipeIvars]
    pub(super) struct SwipeTarget;
    impl SwipeTarget {
        #[unsafe(method(pan:))]
        fn pan(&self, recognizer: &UIPanGestureRecognizer) {
            let Some(view) = recognizer.view() else { return };
            let state = recognizer.state();
            let width = view.bounds().size.width;
            let (leading, trailing) = self.extents();
            if state == UIGestureRecognizerState::Began {
                self.ivars().start.set(self.ivars().offset.get());
            }
            let dx = recognizer.translationInView(Some(&view)).x;
            let offset = g::clamp_swipe(self.ivars().start.get() + dx, width, leading, trailing);
            if state == UIGestureRecognizerState::Began || state == UIGestureRecognizerState::Changed {
                self.apply(&view, offset);
            } else if state == UIGestureRecognizerState::Ended || state == UIGestureRecognizerState::Cancelled {
                let velocity = recognizer.velocityInView(Some(&view)).x;
                let actions = self.ivars().actions.borrow().clone();
                let (target, invoke) = if state == UIGestureRecognizerState::Ended {
                    g::settle_swipe(offset, velocity, width, leading, trailing, &actions)
                } else {
                    (0., None)
                };
                self.animate(&view, target);
                if let Some(value) = invoke {
                    crate::events::emit(self.ivars().id.get(), g::EVENT_ACTION, value as f32, String::new());
                }
            }
        }
        #[unsafe(method(close:))]
        fn close(&self, recognizer: &UIGestureRecognizer) {
            if let Some(view) = recognizer.view() {
                self.animate(&view, 0.);
            }
        }
        #[unsafe(method(invoke:))]
        fn invoke(&self, button: &UIButton) {
            crate::events::emit(self.ivars().id.get(), g::EVENT_ACTION, button.tag() as f32, String::new());
            if let Some(view) = button.superview().and_then(|panel| panel.superview()) {
                self.animate(&view, 0.);
            }
        }
        #[unsafe(method(gestureRecognizerShouldBegin:))]
        fn should_begin(&self, recognizer: &UIGestureRecognizer) -> bool {
            let open = self.ivars().offset.get() != 0.;
            // The tap-to-close recognizer only runs while the row is open.
            recognizer.downcast_ref::<UIPanGestureRecognizer>().map_or(open, |pan| {
                let v = pan.velocityInView(pan.view().as_deref());
                let (leading, trailing) = self.extents();
                v.x.abs() > v.y.abs()
                    && (open || (v.x > 0. && leading > 0.) || (v.x < 0. && trailing > 0.))
            })
        }
    }
);
impl SwipeTarget {
    fn extents(&self) -> (f64, f64) {
        let actions = self.ivars().actions.borrow();
        let extent = |list: &[g::SwipeAction]| {
            list.iter()
                .map(|a| g::action_width(a.title.chars().count()))
                .sum::<f64>()
        };
        (extent(&actions.leading), extent(&actions.trailing))
    }

    /// Shifts the row's content by moving its bounds origin, and places the
    /// revealed actions in the uncovered strip.
    fn apply(&self, view: &UIView, offset: CGFloat) {
        self.ivars().offset.set(offset);
        let mut bounds = view.bounds();
        bounds.origin.x = -offset;
        view.setBounds(bounds);
        let panel = self.ivars().panel.borrow();
        let Some(panel) = panel.as_ref() else { return };
        let height = bounds.size.height;
        let width = bounds.size.width;
        let (x, strip) = if offset < 0. {
            (width, -offset)
        } else {
            (-offset, offset)
        };
        panel.setHidden(offset == 0.);
        panel.setFrame(CGRect::new(CGPoint::new(x, 0.), CGSize::new(strip, height)));
        let actions = self.ivars().actions.borrow();
        let (list, base) = if offset < 0. {
            (&actions.trailing, g::TRAILING)
        } else {
            (&actions.leading, 0)
        };
        let natural: f64 = list
            .iter()
            .map(|a| g::action_width(a.title.chars().count()))
            .sum::<f64>()
            .max(1.);
        let mut cursor = 0.;
        for subview in panel.subviews().iter() {
            let tag = subview.tag() as u32;
            let index = tag.wrapping_sub(base) as usize;
            let Some(action) = list.get(index).filter(|_| tag >= base && tag < base + 16) else {
                subview.setHidden(true);
                continue;
            };
            let share = g::action_width(action.title.chars().count()) / natural * strip;
            subview.setHidden(false);
            subview.setFrame(CGRect::new(
                CGPoint::new(cursor, 0.),
                CGSize::new(share, height),
            ));
            cursor += share;
        }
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

fn install_swipe_actions(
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
    let target: Retained<SwipeTarget> = unsafe {
        msg_send![
            super(SwipeTarget::alloc(mtm).set_ivars(SwipeIvars {
                id: Cell::new(id),
                actions: RefCell::new(actions.clone()),
                offset: Cell::new(0.),
                start: Cell::new(0.),
                panel: RefCell::new(None),
            })),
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

const SWIPE_NAME: &str = "DotNative.swipeActions";
const SWIPE_PANEL_TAG: isize = 0x444e5357; // "DNSW"

pub(super) struct RefreshIvars {
    id: Cell<u32>,
}
define_class!(
    #[unsafe(super(NSObject))]
    #[thread_kind = MainThreadOnly]
    #[name = "DotNativeRefreshTarget"]
    #[ivars = RefreshIvars]
    pub(super) struct RefreshTarget;
    impl RefreshTarget {
        #[unsafe(method(refreshed:))]
        fn refreshed(&self, _control: &AnyObject) {
            crate::events::emit(self.ivars().id.get(), g::EVENT_ACTION, g::REFRESH, String::new());
        }
    }
);

static REFRESH_KEY: u8 = 0;

fn sync_refresh(id: u32, view: &UIView, refresh: Refresh, mtm: MainThreadMarker) {
    let Some(scroll) = view.downcast_ref::<UIScrollView>() else {
        return;
    };
    let current: Option<Retained<objc2_ui_kit::UIControl>> =
        unsafe { msg_send![scroll, refreshControl] };
    if !refresh.enabled {
        if let Some(control) = current {
            unsafe {
                let _: () = msg_send![&control, endRefreshing];
                let _: () = msg_send![scroll, setRefreshControl: None::<&AnyObject>];
            }
        }
        return;
    }
    let control = match current {
        Some(control) => control,
        None => {
            let Some(class) = AnyClass::get(c"UIRefreshControl") else {
                return;
            };
            let control: Retained<objc2_ui_kit::UIControl> = unsafe { msg_send![class, new] };
            let target: Retained<RefreshTarget> = unsafe {
                msg_send![
                    super(RefreshTarget::alloc(mtm).set_ivars(RefreshIvars { id: Cell::new(id) })),
                    init
                ]
            };
            unsafe {
                control.addTarget_action_forControlEvents(
                    Some(&target),
                    sel!(refreshed:),
                    UIControlEvents::ValueChanged,
                );
                objc2::ffi::objc_setAssociatedObject(
                    Retained::as_ptr(&control) as *mut AnyObject,
                    &REFRESH_KEY as *const u8 as *const std::ffi::c_void,
                    Retained::as_ptr(&target) as *mut AnyObject,
                    objc2::ffi::OBJC_ASSOCIATION_RETAIN_NONATOMIC,
                );
                let _: () = msg_send![scroll, setRefreshControl: &*control];
            }
            control
        }
    };
    scroll.setAlwaysBounceVertical(true);
    let refreshing: bool = unsafe { msg_send![&control, isRefreshing] };
    if refresh.refreshing && !refreshing {
        unsafe {
            let _: () = msg_send![&control, beginRefreshing];
        }
    } else if !refresh.refreshing && refreshing {
        unsafe {
            let _: () = msg_send![&control, endRefreshing];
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
