use super::*;
use crate::gestures::{self as g, Refresh};
use objc2::runtime::{AnyClass, AnyObject};
use objc2_app_kit::NSClipView;
use objc2_app_kit::{
    NSClickGestureRecognizer, NSGestureRecognizerState, NSPanGestureRecognizer, NSView,
};
use objc2_core_foundation::CGSize;
use std::cell::RefCell;

pub(super) struct ScrollIvars {
    id: u32,
    drag_origin: Cell<f64>,
    drag_velocity: Cell<Option<(std::time::Instant, f64)>>,
    drag_sample: Cell<Option<(std::time::Instant, f64)>>,
    revision: Cell<u32>,
    observed: Cell<bool>,
    horizontal: Cell<bool>,
    updating: Cell<bool>,
    last: Cell<Option<(u32, f32, f32)>>,
    refresh_enabled: Cell<bool>,
    refreshing: Cell<bool>,
    refresh_armed: Cell<bool>,
    indicator: RefCell<Option<Retained<NSView>>>,
}
define_class!(
    #[unsafe(super(NSScrollView))]
    #[thread_kind=MainThreadOnly]
    #[name="DotNativeMacScrollView"]
    #[ivars=ScrollIvars]
    pub(super) struct NativeScroll;
    impl NativeScroll {
        #[unsafe(method(dragged:))]
        fn dragged(&self, gesture: &NSPanGestureRecognizer) {
            let clip = self.contentView();
            let Some(document) = self.documentView() else { return; };
            let state = self.ivars();
            let horizontal = state.horizontal.get();
            let bounds = clip.bounds();
            if gesture.state() == NSGestureRecognizerState::Began {
                state.drag_velocity.set(None);
                state.drag_sample.set(None);
                state.drag_origin.set(if horizontal { bounds.origin.x } else { bounds.origin.y });
                crate::events::emit(state.id, 13, 1., String::new());
            }
            if matches!(gesture.state(), NSGestureRecognizerState::Began | NSGestureRecognizerState::Changed) {
                let velocity = gesture.velocityInView(Some(self));
                let speed = if horizontal { -velocity.x } else if self.isFlipped() { -velocity.y } else { velocity.y };
                let delta = gesture.translationInView(Some(self));
                let extent = document.frame().size;
                let distance = if horizontal { delta.x } else if self.isFlipped() { delta.y } else { -delta.y };
                let now = std::time::Instant::now();
                let previous = state.drag_sample.replace(Some((now, distance)));
                let estimated = previous.and_then(|(time, position)| {
                    let elapsed = now.duration_since(time).as_secs_f64();
                    (elapsed > 0.001 && elapsed < 0.15).then_some(-(distance-position)/elapsed)
                }).unwrap_or(0.);
                let speed = if speed.abs() >= 30. { speed } else { estimated };
                if speed.abs() >= 10. {
                    state.drag_velocity.set(Some((now, speed)));
                }
                let maximum = if horizontal { extent.width-bounds.size.width } else { extent.height-bounds.size.height };
                let min = if !horizontal && state.refresh_enabled.get() { -REFRESH_TRAVEL } else { 0. };
                let offset = (state.drag_origin.get()-distance).clamp(min, maximum.max(0.));
                document.scrollPoint(if horizontal { CGPoint::new(offset,0.) } else { CGPoint::new(0.,offset) });
                self.layout_indicator(offset);
                self.report();
            }
            if matches!(gesture.state(), NSGestureRecognizerState::Ended | NSGestureRecognizerState::Cancelled | NSGestureRecognizerState::Failed) {
                crate::events::emit(state.id, 13, 0., String::new());
                if gesture.state() == NSGestureRecognizerState::Ended {
                    let velocity = gesture.velocityInView(Some(self));
                    let speed = if horizontal { -velocity.x } else if self.isFlipped() { -velocity.y } else { velocity.y };
                    let speed = if speed.abs() >= 30. { speed } else {
                        state.drag_velocity.get().filter(|(time, _)| time.elapsed().as_millis() < 150).map_or(0., |(time, velocity)| velocity * (-8. * time.elapsed().as_secs_f64()).exp())
                    };
                    crate::events::emit(state.id, 14, speed as f32, String::new());
                    if !horizontal && state.refresh_enabled.get() && !state.refreshing.get() {
                        let pull = self.contentView().bounds().origin.y;
                        if pull < -REFRESH_THRESHOLD {
                            state.refresh_armed.set(true);
                            state.refreshing.set(true);
                            self.layout_indicator(-REFRESH_THRESHOLD);
                            crate::events::emit(state.id, g::EVENT_ACTION, g::REFRESH, String::new());
                        }
                    }
                }
            }
        }
        #[unsafe(method(tapped:))]
        fn tapped(&self, gesture: &NSClickGestureRecognizer) {
            let point = gesture.locationInView(Some(self));
            let y = if self.isFlipped() {point.y} else {self.bounds().size.height-point.y};
            crate::events::emit(self.ivars().id,12,y as f32,String::new());
        }
        #[unsafe(method(reflectScrolledClipView:))]
        fn reflected(&self, clip: &NSClipView) {
            // SAFETY: `self` is the live receiver of this overridden method and
            //         `reflectScrolledClipView:` is declared by the superclass with exactly these
            //         argument and return types.
            unsafe { let _: () = msg_send![super(self), reflectScrolledClipView: clip]; }
            self.report();
        }
    }
);
impl NativeScroll {
    pub(super) fn new(id: u32, mtm: MainThreadMarker) -> Retained<Self> {
        let allocated = Self::alloc(mtm).set_ivars(ScrollIvars {
            id,
            drag_origin: Cell::new(0.),
            drag_velocity: Cell::new(None),
            drag_sample: Cell::new(None),
            revision: Cell::new(0),
            observed: Cell::new(false),
            horizontal: Cell::new(false),
            updating: Cell::new(true),
            last: Cell::new(None),
            refresh_enabled: Cell::new(false),
            refreshing: Cell::new(false),
            refresh_armed: Cell::new(false),
            indicator: RefCell::new(None),
        });
        let scroll: Retained<Self> =
            // SAFETY: `allocated` comes from `alloc` with every ivar initialised, so the superclass
            //         designated initialiser `initWithFrame:` is the required next step; it returns
            //         the initialised instance.
            unsafe { msg_send![super(allocated), initWithFrame: CGRect::ZERO] };
        // SAFETY: `alloc(mtm)` allocates on the main thread and `initWithTarget:action:` is the
        //         recognizer's designated initialiser. The target `scroll` is unretained, but the
        //         recognizer is added to that same view, so it cannot outlive its target; `tapped:`
        //         is implemented by this class.
        let tap: Retained<NSClickGestureRecognizer> = unsafe {
            msg_send![NSClickGestureRecognizer::alloc(mtm), initWithTarget: &*scroll, action: sel!(tapped:)]
        };
        scroll.addGestureRecognizer(&tap);
        // SAFETY: `alloc(mtm)` allocates on the main thread and `initWithTarget:action:` is the
        //         recognizer's designated initialiser. The target `scroll` is unretained, but the
        //         recognizer is added to that same view, so it cannot outlive its target;
        //         `dragged:` is implemented by this class.
        let pan: Retained<NSPanGestureRecognizer> = unsafe {
            msg_send![NSPanGestureRecognizer::alloc(mtm), initWithTarget: &*scroll, action: sel!(dragged:)]
        };
        scroll.addGestureRecognizer(&pan);
        scroll
    }
    pub(super) fn begin_update(&self) {
        self.ivars().updating.set(true);
    }
    pub(super) fn configure(&self, node: &Node, new: bool) {
        let state = self.ivars();
        state.horizontal.set(node.scroll_axis == 1);
        state.observed.set(node.scroll_position.2);
        if new || state.revision.get() != node.scroll_position.0 {
            state.revision.set(node.scroll_position.0);
            if let Some(document) = self.documentView() {
                let viewport = self.contentView().bounds().size;
                let extent = document.frame().size;
                let offset = node.scroll_position.1 as f64;
                document.scrollPoint(if state.horizontal.get() {
                    CGPoint::new(offset.min((extent.width - viewport.width).max(0.)), 0.)
                } else {
                    CGPoint::new(0., offset.min((extent.height - viewport.height).max(0.)))
                });
            }
        }
        state.updating.set(false);
        self.report();
    }
    fn report(&self) {
        let state = self.ivars();
        if !state.observed.get() || state.updating.get() {
            return;
        }
        let bounds = self.contentView().bounds();
        let Some(document) = self.documentView() else {
            return;
        };
        let extent = document.frame().size;
        let (offset, viewport, total) = if state.horizontal.get() {
            (bounds.origin.x, bounds.size.width, extent.width)
        } else {
            (bounds.origin.y, bounds.size.height, extent.height)
        };
        let viewport = viewport.max(0.) as f32;
        let offset = (offset as f32).clamp(0., (total as f32 - viewport).max(0.));
        let value = (state.revision.get(), offset, viewport);
        if state.last.replace(Some(value)) != Some(value) {
            crate::events::emit(state.id, 10, offset, format!("{}:{}", value.0, viewport));
        }
    }

    pub(super) fn sync_refresh(&self, refresh: Refresh) {
        let enabled = refresh.enabled && !self.ivars().horizontal.get();
        self.ivars().refresh_enabled.set(enabled);
        let was = self.ivars().refreshing.replace(refresh.refreshing);
        if !enabled {
            self.ivars().refresh_armed.set(false);
            self.remove_indicator();
            return;
        }
        self.ensure_indicator();
        if refresh.refreshing {
            self.spin_indicator(true);
            self.layout_indicator(-REFRESH_THRESHOLD);
        } else {
            self.ivars().refresh_armed.set(false);
            self.spin_indicator(false);
            if was {
                self.layout_indicator(0.);
            } else {
                self.layout_indicator(self.contentView().bounds().origin.y.min(0.));
            }
        }
    }

    fn ensure_indicator(&self) {
        if self.ivars().indicator.borrow().is_some() {
            return;
        }
        let Some(class) = AnyClass::get(c"NSProgressIndicator") else {
            return;
        };
        // SAFETY: `class` is the NSProgressIndicator class (looked up above) and `new` returns a
        //         retained, initialised instance.
        let indicator: Retained<AnyObject> = unsafe { msg_send![class, new] };
        let Ok(indicator) = indicator.downcast::<NSView>() else {
            return;
        };
        indicator.setFrame(CGRect::new(CGPoint::ZERO, CGSize::new(16., 16.)));
        // SAFETY: `indicator` is the live NSProgressIndicator; `setStyle:` and `setControlSize:`
        //         take NSInteger enum values (1 is spinning and small) and
        //         `setDisplayedWhenStopped:` a BOOL.
        unsafe {
            let _: () = msg_send![&indicator, setStyle: 1isize]; // spinning
            let _: () = msg_send![&indicator, setDisplayedWhenStopped: false];
            let _: () = msg_send![&indicator, setControlSize: 1isize]; // small
        }
        indicator.setHidden(true);
        self.addSubview(&indicator);
        *self.ivars().indicator.borrow_mut() = Some(indicator);
    }

    fn remove_indicator(&self) {
        if let Some(indicator) = self.ivars().indicator.borrow_mut().take() {
            indicator.removeFromSuperview();
        }
    }

    fn spin_indicator(&self, on: bool) {
        let Some(indicator) = self.ivars().indicator.borrow().clone() else {
            return;
        };
        // SAFETY: `indicator` is the live NSProgressIndicator retained in this scroll view;
        //         `startAnimation:` and `stopAnimation:` take a nullable sender.
        unsafe {
            if on {
                let _: () = msg_send![&indicator, startAnimation: None::<&AnyObject>];
            } else {
                let _: () = msg_send![&indicator, stopAnimation: None::<&AnyObject>];
            }
        }
    }

    fn layout_indicator(&self, pull: f64) {
        let Some(indicator) = self.ivars().indicator.borrow().clone() else {
            return;
        };
        let bounds = self.bounds();
        let visible = self.ivars().refreshing.get() || pull < -8.;
        indicator.setHidden(!visible);
        if visible {
            self.spin_indicator(true);
        }
        let size = 16.;
        let y = if self.isFlipped() {
            (-pull - size).max(4.)
        } else {
            bounds.size.height - 4. - size + pull.min(0.)
        };
        indicator.setFrame(CGRect::new(
            CGPoint::new(((bounds.size.width - size) * 0.5).max(0.), y),
            CGSize::new(size, size),
        ));
    }
}

const REFRESH_TRAVEL: f64 = 80.;
const REFRESH_THRESHOLD: f64 = 56.;
