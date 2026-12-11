//! Row swipe actions (opcode 62): the pan target and the revealed action panel.
//! All calls below require the main thread, proven by `MainThreadMarker`.
use super::*;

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

pub(super) const SWIPE_NAME: &str = "DotNative.swipeActions";
pub(super) const SWIPE_PANEL_TAG: isize = 0x444e5357; // "DNSW"
