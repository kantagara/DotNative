use super::*;

pub(super) static SWIPE_KEY: u8 = 1;
pub(super) static PANEL_KEY: u8 = 2;
pub(super) fn mark_swipe_panel(panel: &NSView) {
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
    !unsafe {
        objc2::ffi::objc_getAssociatedObject(
            view as *const NSView as *const AnyObject,
            &PANEL_KEY as *const u8 as *const std::ffi::c_void,
        )
    }
    .is_null()
}
pub(super) fn swipe_ours(recognizer: &NSGestureRecognizer) -> bool {
    !unsafe {
        objc2::ffi::objc_getAssociatedObject(
            recognizer as *const NSGestureRecognizer as *const AnyObject,
            &SWIPE_KEY as *const u8 as *const std::ffi::c_void,
        )
    }
    .is_null()
}
pub(super) fn color(v: [u8; 4]) -> Retained<NSColor> {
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
    pub(super) fn extents(&self) -> (f64, f64) {
        let actions = self.ivars().actions.borrow();
        let extent = |list: &[g::SwipeAction]| {
            list.iter()
                .map(|a| g::action_width(a.title.chars().count()))
                .sum::<f64>()
        };
        (extent(&actions.leading), extent(&actions.trailing))
    }

    pub(super) fn apply(&self, view: &NSView, offset: CGFloat) {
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
