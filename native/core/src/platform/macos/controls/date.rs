use super::*;

objc2::extern_class!(
    #[unsafe(super(NSControl, NSView, NSResponder, NSObject))]
    #[thread_kind = MainThreadOnly]
    #[name = "NSDatePicker"]
    pub(super) struct AppKitDatePicker;
);
pub(super) struct DateState {
    pub(super) id: u32,
    pub(super) spec: Cell<DateSpec>,
}
define_class!(
    #[unsafe(super(AppKitDatePicker, NSControl, NSView, NSResponder, NSObject))]
    #[thread_kind = MainThreadOnly]
    #[name = "DotNativeMacDatePicker"]
    #[ivars = DateState]
    pub(super) struct NativeDate;
    impl NativeDate {
        #[unsafe(method(dotnativeDate:))]
        fn changed(&self, _sender: Option<&AnyObject>) {
            // SAFETY: `self` is the NSDatePicker subclass this action runs on; `dateValue` takes no
            //         arguments and returns an optional NSDate.
            let date: Option<Retained<AnyObject>> = unsafe { msg_send![self, dateValue] };
            let Some(date) = date else { return };
            // SAFETY: `date` is a live NSDate (retained above); `timeIntervalSince1970` returns an
            //         NSTimeInterval, matching `f64`.
            let seconds: f64 = unsafe { msg_send![&*date, timeIntervalSince1970] };
            let spec = self.ivars().spec.get();
            nc::emit_date(self.ivars().id, spec.from_unix_millis(seconds * 1000.));
        }
    }
);
impl NativeDate {
    pub(super) fn make(id: u32, mtm: MainThreadMarker) -> Retained<Self> {
        let allocated = Self::alloc(mtm).set_ivars(DateState {
            id,
            spec: Cell::new(DateSpec::default()),
        });
        let view: Retained<Self> =
            // SAFETY: `allocated` comes from `alloc` with every ivar initialised, so the superclass
            //         designated initialiser `initWithFrame:` is the required next step; it returns
            //         the initialised instance.
            unsafe { msg_send![super(allocated), initWithFrame: CGRect::ZERO] };
        // SAFETY: `view` is the live NSDatePicker just initialised; the target is the view itself,
        //         so it cannot outlive its target, and `dotnativeDate:` is implemented by this
        //         class.
        unsafe {
            view.setTarget(Some(&view));
            view.setAction(Some(sel!(dotnativeDate:)));
        }
        view
    }
}
pub(super) fn date(millis: f64) -> Retained<AnyObject> {
    let class = AnyClass::get(c"NSDate").expect("NSDate");
    // SAFETY: `class` is the NSDate class and `dateWithTimeIntervalSince1970:` takes one
    //         NSTimeInterval and returns a retained, non-null NSDate.
    unsafe { msg_send![class, dateWithTimeIntervalSince1970: millis / 1000.] }
}
pub(super) fn configure_date(view: &AppKitDatePicker, spec: DateSpec) {
    // NSDatePickerElementFlags: hour+minute 0x0c, year+month+day 0xe0.
    let elements: usize = match spec.mode {
        nc::DATE_MODE_TIME => 0x0c,
        nc::DATE_MODE_DATE => 0xe0,
        _ => 0xec,
    };
    // NSDatePickerStyle: 0 text field and stepper, 1 clock and calendar.
    let style: usize = if spec.style == nc::DATE_STYLE_INLINE {
        1
    } else {
        0
    };
    let zone_class = AnyClass::get(c"NSTimeZone").expect("NSTimeZone");
    // SAFETY: `zone_class` is the NSTimeZone class; `localTimeZone` takes no arguments and
    //         `timeZoneWithName:` one live NSString, and both return an optional NSTimeZone.
    let zone: Option<Retained<AnyObject>> = unsafe {
        if spec.mode == nc::DATE_MODE_DATE_TIME {
            msg_send![zone_class, localTimeZone]
        } else {
            msg_send![zone_class, timeZoneWithName: &*NSString::from_str("UTC")]
        }
    };
    let bound = |value: Option<i64>| value.map(|v| date(spec.unix_millis(v)));
    // SAFETY: `view` is the live NSDatePicker passed by the caller; each setter takes the declared
    //         type: NSInteger style, NSUInteger element flags, and optional NSTimeZone or NSDate
    //         objects that live for the call.
    unsafe {
        let _: () = msg_send![view, setDatePickerStyle: style];
        let _: () = msg_send![view, setDatePickerElements: elements];
        let _: () = msg_send![view, setTimeZone: zone.as_deref()];
        let _: () = msg_send![view, setMinDate: bound(spec.min).as_deref()];
        let _: () = msg_send![view, setMaxDate: bound(spec.max).as_deref()];
        let _: () = msg_send![view, setDateValue: &*date(spec.unix_millis(spec.value))];
    }
}
