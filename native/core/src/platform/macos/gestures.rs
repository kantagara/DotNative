//! AppKit gesture recognizers (opcode 60), pull-to-refresh (61) and row swipe
//! actions (62). Click, press, pan, trackpad magnification and rotation are
//! native; swipes are classified from a mouse or trackpad drag's release
//! velocity. Refresh uses overscroll on DotNativeMacScrollView; swipe actions
//! shift the row's bounds like the iOS adapter.
use crate::gestures::{self as g, Gestures, SwipeActions};
use crate::{Kind, Node};
use objc2::{
    define_class, msg_send,
    rc::{Allocated, Retained},
    runtime::{AnyClass, AnyObject, NSObject, Sel},
    sel, ClassType, DefinedClass, MainThreadMarker, MainThreadOnly, Message,
};
use objc2_app_kit::{
    NSBezelStyle, NSButton, NSColor, NSGestureRecognizer, NSGestureRecognizerState,
    NSPanGestureRecognizer, NSScrollView, NSView,
};
use objc2_core_foundation::{CGFloat, CGPoint, CGRect, CGSize};
use objc2_foundation::{NSObjectProtocol, NSString};
use std::{
    cell::{Cell, RefCell},
    sync::Arc,
    time::Instant,
};

static TARGET_KEY: u8 = 0;

fn key() -> *const std::ffi::c_void {
    &TARGET_KEY as *const u8 as *const std::ffi::c_void
}

fn ours(recognizer: &NSGestureRecognizer) -> bool {
    !unsafe {
        objc2::ffi::objc_getAssociatedObject(
            recognizer as *const NSGestureRecognizer as *const AnyObject,
            key(),
        )
    }
    .is_null()
}

fn remove_ours(view: &NSView) {
    for recognizer in view.gestureRecognizers().iter() {
        if ours(&recognizer) {
            view.removeGestureRecognizer(&recognizer);
        }
    }
}

fn phase(recognizer: &NSGestureRecognizer) -> Option<f32> {
    let state = recognizer.state();
    [
        (NSGestureRecognizerState::Began, g::BEGAN),
        (NSGestureRecognizerState::Changed, g::CHANGED),
        (NSGestureRecognizerState::Ended, g::ENDED),
        (NSGestureRecognizerState::Cancelled, g::CANCELLED),
    ]
    .into_iter()
    .find(|(s, _)| *s == state)
    .map(|(_, v)| v)
}

fn location(recognizer: &NSGestureRecognizer) -> CGPoint {
    let view = recognizer.view();
    recognizer.locationInView(view.as_deref())
}

pub(super) struct TargetIvars {
    id: Cell<u32>,
    gestures: Cell<Gestures>,
    // (time, value) of the previous magnification/rotation report, for velocity.
    magnify: Cell<Option<(Instant, f64)>>,
    rotate: Cell<Option<(Instant, f64)>>,
    swipe_pan: Cell<usize>,
}
define_class!(
    #[unsafe(super(NSObject))]
    #[thread_kind = MainThreadOnly]
    #[name = "DotNativeMacGestureTarget"]
    #[ivars = TargetIvars]
    pub(super) struct GestureTarget;
    impl GestureTarget {
        #[unsafe(method(click:))]
        fn click(&self, recognizer: &NSGestureRecognizer) {
            if recognizer.state() == NSGestureRecognizerState::Ended {
                let p = location(recognizer);
                let count = self.ivars().gestures.get().tap_count;
                g::emit(self.ivars().id.get(), g::EVENT_TAP, count as f32, &[p.x, p.y]);
            }
        }
        #[unsafe(method(press:))]
        fn press(&self, recognizer: &NSGestureRecognizer) {
            if let Some(phase) = phase(recognizer).filter(|p| *p != g::CHANGED) {
                let p = location(recognizer);
                g::emit(self.ivars().id.get(), g::EVENT_LONG_PRESS, phase, &[p.x, p.y]);
            }
        }
        #[unsafe(method(pan:))]
        fn pan(&self, recognizer: &NSPanGestureRecognizer) {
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
        #[unsafe(method(swipe:))]
        fn swipe(&self, recognizer: &NSPanGestureRecognizer) {
            if recognizer.state() == NSGestureRecognizerState::Ended {
                let view = recognizer.view();
                let t = recognizer.translationInView(view.as_deref());
                let v = recognizer.velocityInView(view.as_deref());
                let allowed = self.ivars().gestures.get().swipe;
                let direction = g::swipe_direction(t.x, t.y, v.x, v.y, allowed);
                if direction != 0 {
                    let p = location(recognizer);
                    g::emit(self.ivars().id.get(), g::EVENT_SWIPE, direction as f32, &[p.x, p.y]);
                }
            }
        }
        #[unsafe(method(magnify:))]
        fn magnify(&self, recognizer: &NSGestureRecognizer) {
            if let Some(phase) = phase(recognizer) {
                let magnification: CGFloat = unsafe { msg_send![recognizer, magnification] };
                let scale = 1. + magnification;
                let velocity = velocity(&self.ivars().magnify, phase, scale);
                let p = location(recognizer);
                g::emit(self.ivars().id.get(), g::EVENT_PINCH, phase, &[scale, velocity, p.x, p.y]);
            }
        }
        #[unsafe(method(rotate:))]
        fn rotate(&self, recognizer: &NSGestureRecognizer) {
            if let Some(phase) = phase(recognizer) {
                // AppKit reports counterclockwise-positive radians; the protocol is clockwise.
                let rotation: CGFloat = unsafe { msg_send![recognizer, rotation] };
                let radians = -rotation;
                let velocity = velocity(&self.ivars().rotate, phase, radians);
                let p = location(recognizer);
                g::emit(self.ivars().id.get(), g::EVENT_ROTATION, phase, &[radians, velocity, p.x, p.y]);
            }
        }
        // Gesture arena: axis-constrained pans begin only when dominant on their axis.
        #[unsafe(method(gestureRecognizerShouldBegin:))]
        fn should_begin(&self, recognizer: &NSGestureRecognizer) -> bool {
            let swipe = recognizer as *const NSGestureRecognizer as usize == self.ivars().swipe_pan.get();
            recognizer.downcast_ref::<NSPanGestureRecognizer>().filter(|_| !swipe).is_none_or(|pan| {
                let v = pan.velocityInView(pan.view().as_deref());
                match self.ivars().gestures.get().pan_axis {
                    1 => v.x.abs() > v.y.abs(),
                    2 => v.y.abs() > v.x.abs(),
                    _ => true,
                }
            })
        }
        #[unsafe(method(gestureRecognizer:shouldRecognizeSimultaneouslyWithGestureRecognizer:))]
        fn simultaneous(&self, recognizer: &NSGestureRecognizer, other: &NSGestureRecognizer) -> bool {
            // Recognizers of one node (pan + swipe, magnify + rotate) combine;
            // a pan opts in to running alongside an enclosing scroll view.
            let same_node = ours(other) && other.view() == recognizer.view();
            let scroll = other.view().is_some_and(|v| v.isKindOfClass(NSScrollView::class()));
            same_node
                || (self.ivars().gestures.get().flags & g::SIMULTANEOUS != 0
                    && recognizer.downcast_ref::<NSPanGestureRecognizer>().is_some()
                    && scroll)
        }
    }
);

fn velocity(last: &Cell<Option<(Instant, f64)>>, phase: f32, value: f64) -> f64 {
    let now = Instant::now();
    let result = match last.get() {
        Some((time, previous)) if phase != g::BEGAN => {
            let dt = now.duration_since(time).as_secs_f64();
            if dt > 0. {
                (value - previous) / dt
            } else {
                0.
            }
        }
        _ => 0.,
    };
    last.set((phase == g::BEGAN || phase == g::CHANGED).then_some((now, value)));
    result
}

fn install(id: u32, view: &NSView, gestures: Gestures, mtm: MainThreadMarker) {
    remove_ours(view);
    if gestures.mask == 0 {
        return;
    }
    let target: Retained<GestureTarget> = unsafe {
        msg_send![
            super(GestureTarget::alloc(mtm).set_ivars(TargetIvars {
                id: Cell::new(id),
                gestures: Cell::new(gestures),
                magnify: Cell::new(None),
                rotate: Cell::new(None),
                swipe_pan: Cell::new(0),
            })),
            init
        ]
    };
    let add = |class: &std::ffi::CStr, action: Sel| -> Option<Retained<NSGestureRecognizer>> {
        let class = AnyClass::get(class)?;
        let target: &AnyObject = &target;
        let recognizer: Retained<NSGestureRecognizer> = unsafe {
            let allocated: Allocated<NSGestureRecognizer> = msg_send![class, alloc];
            msg_send![allocated, initWithTarget: target, action: action]
        };
        unsafe {
            let _: () = msg_send![&recognizer, setDelegate: target];
            objc2::ffi::objc_setAssociatedObject(
                Retained::as_ptr(&recognizer) as *mut AnyObject,
                key(),
                target as *const AnyObject as *mut AnyObject,
                objc2::ffi::OBJC_ASSOCIATION_RETAIN_NONATOMIC,
            );
        }
        view.addGestureRecognizer(&recognizer);
        Some(recognizer)
    };
    if gestures.has(g::TAP) {
        if let Some(r) = add(c"NSClickGestureRecognizer", sel!(click:)) {
            unsafe {
                let _: () = msg_send![&r, setNumberOfClicksRequired: gestures.tap_count as isize];
            }
        }
    }
    if gestures.has(g::LONG_PRESS) {
        if let Some(r) = add(c"NSPressGestureRecognizer", sel!(press:)) {
            unsafe {
                let _: () = msg_send![&r, setMinimumPressDuration: gestures.long_press as f64];
            }
        }
    }
    if gestures.has(g::PAN) {
        add(c"NSPanGestureRecognizer", sel!(pan:));
    }
    if gestures.has(g::SWIPE) {
        if let Some(r) = add(c"NSPanGestureRecognizer", sel!(swipe:)) {
            target.ivars().swipe_pan.set(Retained::as_ptr(&r) as usize);
        }
    }
    if gestures.has(g::PINCH) {
        add(c"NSMagnificationGestureRecognizer", sel!(magnify:));
    }
    if gestures.has(g::ROTATION) {
        add(c"NSRotationGestureRecognizer", sel!(rotate:));
    }
}

/// Applies opcode 60 changes; `old` is None for new or recycled views.
pub(super) fn sync(id: u32, view: &NSView, old: Option<&Node>, node: &Node, mtm: MainThreadMarker) {
    if old.is_none_or(|o| o.gestures != node.gestures) {
        install(id, view, node.gestures, mtm);
    }
    if old.is_none_or(|o| o.swipe_actions != node.swipe_actions)
        && (old.is_some()
            || !node.swipe_actions.is_empty()
            || view.bounds().origin.x != 0.
            || view.subviews().iter().any(|s| swipe_panel(&s)))
    {
        install_swipe_actions(id, view, &node.swipe_actions, mtm);
    }
    if node.kind == Kind::ScrollView
        && old.is_none_or(|o| o.refresh != node.refresh || o.scroll_axis != node.scroll_axis)
    {
        if let Some(scroll) = native_scroll(view) {
            scroll.sync_refresh(node.refresh);
        }
    }
}

fn native_scroll(view: &NSView) -> Option<Retained<super::scroll::NativeScroll>> {
    if let Some(scroll) = view.downcast_ref::<super::scroll::NativeScroll>() {
        return Some(scroll.retain());
    }
    view.subviews().iter().find_map(|child| {
        child
            .downcast_ref::<super::scroll::NativeScroll>()
            .map(|s| s.retain())
    })
}

static SWIPE_KEY: u8 = 1;
static PANEL_KEY: u8 = 2;

fn mark_swipe_panel(panel: &NSView) {
    unsafe {
        objc2::ffi::objc_setAssociatedObject(
            panel as *const NSView as *mut AnyObject,
            &PANEL_KEY as *const u8 as *const std::ffi::c_void,
            panel as *const NSView as *mut AnyObject,
            objc2::ffi::OBJC_ASSOCIATION_ASSIGN,
        );
    }
}

fn swipe_panel(view: &NSView) -> bool {
    !unsafe {
        objc2::ffi::objc_getAssociatedObject(
            view as *const NSView as *const AnyObject,
            &PANEL_KEY as *const u8 as *const std::ffi::c_void,
        )
    }
    .is_null()
}

fn swipe_ours(recognizer: &NSGestureRecognizer) -> bool {
    !unsafe {
        objc2::ffi::objc_getAssociatedObject(
            recognizer as *const NSGestureRecognizer as *const AnyObject,
            &SWIPE_KEY as *const u8 as *const std::ffi::c_void,
        )
    }
    .is_null()
}

fn color(v: [u8; 4]) -> Retained<NSColor> {
    NSColor::colorWithSRGBRed_green_blue_alpha(
        v[0] as f64 / 255.,
        v[1] as f64 / 255.,
        v[2] as f64 / 255.,
        v[3] as f64 / 255.,
    )
}

pub(super) struct SwipeIvars {
    id: Cell<u32>,
    actions: RefCell<Arc<SwipeActions>>,
    offset: Cell<f64>,
    start: Cell<f64>,
    panel: RefCell<Option<Retained<NSView>>>,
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
            let Some(view) = recognizer.view() else { return };
            let state = recognizer.state();
            let width = view.bounds().size.width;
            let (leading, trailing) = self.extents();
            if state == NSGestureRecognizerState::Began {
                self.ivars().start.set(self.ivars().offset.get());
            }
            let dx = recognizer.translationInView(Some(&view)).x;
            let offset = g::clamp_swipe(self.ivars().start.get() + dx, width, leading, trailing);
            if state == NSGestureRecognizerState::Began || state == NSGestureRecognizerState::Changed {
                self.apply(&view, offset);
            } else if state == NSGestureRecognizerState::Ended
                || state == NSGestureRecognizerState::Cancelled
            {
                let velocity = recognizer.velocityInView(Some(&view)).x;
                let actions = self.ivars().actions.borrow().clone();
                let (target, invoke) = if state == NSGestureRecognizerState::Ended {
                    g::settle_swipe(offset, velocity, width, leading, trailing, &actions)
                } else {
                    (0., None)
                };
                self.apply(&view, target);
                if let Some(value) = invoke {
                    crate::events::emit(
                        self.ivars().id.get(),
                        g::EVENT_ACTION,
                        value as f32,
                        String::new(),
                    );
                }
            }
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
            crate::events::emit(
                self.ivars().id.get(),
                g::EVENT_ACTION,
                button.tag() as f32,
                String::new(),
            );
            if let Some(view) = unsafe { button.superview().and_then(|panel| panel.superview()) } {
                self.apply(&view, 0.);
            }
        }
        #[unsafe(method(gestureRecognizerShouldBegin:))]
        fn should_begin(&self, recognizer: &NSGestureRecognizer) -> bool {
            let open = self.ivars().offset.get() != 0.;
            recognizer.downcast_ref::<NSPanGestureRecognizer>().map_or(open, |pan| {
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

    fn apply(&self, view: &NSView, offset: CGFloat) {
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
            let Some(button) = subview.downcast_ref::<NSButton>() else {
                subview.setHidden(true);
                continue;
            };
            let tag = button.tag() as u32;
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
            view.addSubview(panel);
        }
    }

    fn configure(&self, view: &NSView, actions: Arc<SwipeActions>, mtm: MainThreadMarker) {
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

fn install_swipe_actions(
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
        mark_swipe_panel(panel);
    }
    let object: &AnyObject = &target;
    let add = |class: &std::ffi::CStr, action: Sel| {
        let Some(class) = AnyClass::get(class) else {
            return;
        };
        let recognizer: Retained<NSGestureRecognizer> = unsafe {
            let allocated: Allocated<NSGestureRecognizer> = msg_send![class, alloc];
            msg_send![allocated, initWithTarget: object, action: action]
        };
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
