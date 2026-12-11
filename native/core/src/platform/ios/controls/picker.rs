//! UIKit Picker (menu or wheel) and DatePicker controls.
//! All calls below require the main thread, proven by `MainThreadMarker`.
use super::*;

pub(super) struct PickerIvars {
    id: u32,
    items: RefCell<Vec<Retained<NSString>>>,
    style: Cell<Option<u8>>,
    button: RefCell<Option<Retained<UIButton>>>,
    wheel: RefCell<Option<Retained<UIPickerView>>>,
}
define_class!(
    #[unsafe(super(UIView))]
    #[thread_kind=MainThreadOnly]
    #[name="DotNativePickerHost"]
    #[ivars=PickerIvars]
    pub(super) struct PickerHost;
    impl PickerHost {
        #[unsafe(method(numberOfComponentsInPickerView:))]
        fn components(&self, _picker: &UIPickerView) -> NSInteger { 1 }
        #[unsafe(method(pickerView:numberOfRowsInComponent:))]
        fn rows(&self, _picker: &UIPickerView, _component: NSInteger) -> NSInteger {
            self.ivars().items.borrow().len() as NSInteger
        }
        #[unsafe(method_id(pickerView:titleForRow:forComponent:))]
        fn title(&self, _picker: &UIPickerView, row: NSInteger, _component: NSInteger) -> Option<Retained<NSString>> {
            self.ivars().items.borrow().get(row as usize).cloned()
        }
        #[unsafe(method(pickerView:didSelectRow:inComponent:))]
        fn selected(&self, _picker: &UIPickerView, row: NSInteger, _component: NSInteger) {
            nc::emit_picker(self.ivars().id, row as i32);
        }
    }
);
impl PickerHost {
    pub(super) fn new(id: u32, mtm: MainThreadMarker) -> Retained<Self> {
        let allocated = Self::alloc(mtm).set_ivars(PickerIvars {
            id,
            items: RefCell::new(Vec::new()),
            style: Cell::new(None),
            button: RefCell::new(None),
            wheel: RefCell::new(None),
        });
        // SAFETY: `allocated` comes from `alloc` with every ivar initialised, so the superclass
        //         designated initialiser `initWithFrame:` is the required next step; it returns the
        //         initialised instance.
        unsafe { msg_send![super(allocated), initWithFrame: CGRect::ZERO] }
    }
}

pub(super) fn empty_picker() -> PickerSpec {
    PickerSpec {
        selected: -1,
        style: nc::PICKER_MENU,
        placeholder: Arc::from(""),
        items: Arc::from([]),
    }
}

pub(super) fn menu_button(mtm: MainThreadMarker) -> Retained<UIButton> {
    let button = UIButton::buttonWithType(UIButtonType::System, mtm);
    button
        .setContentHorizontalAlignment(objc2_ui_kit::UIControlContentHorizontalAlignment::Leading);
    button.setImage_forState(
        UIImage::systemImageNamed(&ns("chevron.up.chevron.down")).as_deref(),
        UIControlState::Normal,
    );
    // Trailing chevron, like a native pop-up button.
    button.setSemanticContentAttribute(objc2_ui_kit::UISemanticContentAttribute::ForceRightToLeft);
    button
}

pub(super) fn style_button(button: &UIButton, node: &Node, title: &str, placeholder: bool) {
    button.setTitle_forState(Some(&ns(title)), UIControlState::Normal);
    let [r, g, b, a] = node.style.foreground;
    let alpha = if placeholder { a / 2 } else { a };
    button.setTitleColor_forState(Some(&color([r, g, b, alpha])), UIControlState::Normal);
    if let Some(label) = button.titleLabel() {
        // SAFETY: `label` is the live UILabel of `button` and the font is a live UIFont that lives
        //         for the call; `setFont:` takes one UIFont.
        unsafe {
            label.setFont(Some(&UIFont::systemFontOfSize(
                node.style.font_size as CGFloat,
            )))
        };
    }
}

pub(super) fn configure_picker(host: &PickerHost, node: &Node) {
    let mtm = host.mtm();
    let fallback = empty_picker();
    let spec = node.widget.picker().unwrap_or(&fallback);
    let ivars = host.ivars();
    *ivars.items.borrow_mut() = spec.items.iter().map(|item| ns(item)).collect();
    let wheel = spec.style == nc::PICKER_WHEEL;
    if ivars.style.get() != Some(spec.style) {
        if let Some(old) = ivars.button.borrow_mut().take() {
            old.removeFromSuperview();
        }
        if let Some(old) = ivars.wheel.borrow_mut().take() {
            old.removeFromSuperview();
        }
        let child: Retained<UIView> = if wheel {
            let picker = UIPickerView::initWithFrame(UIPickerView::alloc(mtm), host.bounds());
            // SAFETY: `picker` is the live UIPickerView just created and `host` the live view
            //         implementing both protocols; the data source and delegate are weak, and
            //         `host` owns the picker, so neither can dangle.
            unsafe {
                let _: () = msg_send![&picker, setDataSource: host];
                let _: () = msg_send![&picker, setDelegate: host];
            }
            *ivars.wheel.borrow_mut() = Some(picker.clone());
            Retained::into_super(picker)
        } else {
            let button = menu_button(mtm);
            *ivars.button.borrow_mut() = Some(button.clone());
            Retained::into_super(Retained::into_super(button))
        };
        child.setAutoresizingMask(
            UIViewAutoresizing::FlexibleWidth | UIViewAutoresizing::FlexibleHeight,
        );
        child.setFrame(host.bounds());
        host.addSubview(&child);
        ivars.style.set(Some(spec.style));
    }
    if let Some(picker) = ivars.wheel.borrow().as_ref() {
        picker.reloadAllComponents();
        if spec.selected >= 0 {
            picker.selectRow_inComponent_animated(spec.selected as NSInteger, 0, false);
        }
        picker.setUserInteractionEnabled(node.enabled);
        picker.setAlpha(if node.enabled { 1. } else { 0.5 });
    }
    if let Some(button) = ivars.button.borrow().as_ref() {
        let id = ivars.id;
        let actions: Vec<Retained<UIMenuElement>> = ivars
            .items
            .borrow()
            .iter()
            .enumerate()
            .map(|(index, title)| {
                let handler = RcBlock::new(move |_action: NonNull<UIAction>| {
                    nc::emit_picker(id, index as i32);
                });
                // SAFETY: UIKit copies the handler block.
                let action = unsafe {
                    UIAction::actionWithTitle_image_identifier_handler(
                        title,
                        None,
                        None,
                        RcBlock::as_ptr(&handler),
                        mtm,
                    )
                };
                if index as i32 == spec.selected {
                    action.setState(UIMenuElementState::On);
                }
                Retained::into_super(action)
            })
            .collect();
        let menu = UIMenu::menuWithChildren(&NSArray::from_retained_slice(&actions), mtm);
        button.setMenu(Some(&menu));
        button.setShowsMenuAsPrimaryAction(true);
        let (title, placeholder) = match spec.items.get(spec.selected.max(0) as usize) {
            Some(item) if spec.selected >= 0 => (item.as_ref(), false),
            _ => (spec.placeholder.as_ref(), true),
        };
        style_button(button, node, title, placeholder);
        button.setEnabled(node.enabled);
    }
}

// ------------------------------------------------------------ DatePicker

pub(super) struct DateIvars {
    id: u32,
    spec: Cell<nc::DateSpec>,
}
define_class!(
    #[unsafe(super(UIDatePicker))]
    #[thread_kind=MainThreadOnly]
    #[name="DotNativeDatePicker"]
    #[ivars=DateIvars]
    pub(super) struct NativeDatePicker;
    impl NativeDatePicker {
        #[unsafe(method(dotnativeDate:))]
        fn changed(&self, _sender: &UIDatePicker) {
            let spec = self.ivars().spec.get();
            let millis = self.date().timeIntervalSince1970() * 1000.;
            nc::emit_date(self.ivars().id, spec.from_unix_millis(millis));
        }
    }
);
impl NativeDatePicker {
    pub(super) fn new(id: u32, mtm: MainThreadMarker) -> Retained<Self> {
        let allocated = Self::alloc(mtm).set_ivars(DateIvars {
            id,
            spec: Cell::new(nc::DateSpec::default()),
        });
        let picker: Retained<Self> =
            // SAFETY: `allocated` comes from `alloc` with every ivar initialised, so the superclass
            //         designated initialiser `initWithFrame:` is the required next step; it returns
            //         the initialised instance.
            unsafe { msg_send![super(allocated), initWithFrame: CGRect::ZERO] };
        // SAFETY: `picker` is the live UIDatePicker just initialised; the target is the picker
        //         itself (unretained, so it cannot outlive its target) and `dotnativeDate:` is
        //         implemented by this class.
        unsafe {
            picker.addTarget_action_forControlEvents(
                Some(&picker),
                sel!(dotnativeDate:),
                UIControlEvents::ValueChanged,
            );
        }
        picker
    }
}

pub(super) fn configure_date(picker: &UIDatePicker, node: &Node) {
    let spec = node.widget.date();
    if let Some(native) = picker.downcast_ref::<NativeDatePicker>() {
        native.ivars().spec.set(spec);
    }
    picker.setDatePickerMode(match spec.mode {
        nc::DATE_MODE_DATE => UIDatePickerMode::Date,
        nc::DATE_MODE_TIME => UIDatePickerMode::Time,
        _ => UIDatePickerMode::DateAndTime,
    });
    picker.setPreferredDatePickerStyle(match spec.style {
        nc::DATE_STYLE_INLINE => UIDatePickerStyle::Inline,
        nc::DATE_STYLE_WHEELS => UIDatePickerStyle::Wheels,
        _ => UIDatePickerStyle::Compact,
    });
    // Date and time values are UTC calendar fields; instants display locally.
    let zone = if spec.mode == nc::DATE_MODE_DATE_TIME {
        NSTimeZone::localTimeZone()
    } else {
        NSTimeZone::timeZoneForSecondsFromGMT(0)
    };
    picker.setTimeZone(Some(&zone));
    let date = |value: i64| NSDate::dateWithTimeIntervalSince1970(spec.unix_millis(value) / 1000.);
    picker.setMinimumDate(spec.min.map(date).as_deref());
    picker.setMaximumDate(spec.max.map(date).as_deref());
    picker.setDate_animated(&date(spec.value), false);
}
