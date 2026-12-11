//! UIRefreshControl (opcode 61) on scroll views.
//! All calls below require the main thread, proven by `MainThreadMarker`.
use super::*;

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

pub(super) static REFRESH_KEY: u8 = 0;

pub(super) fn sync_refresh(id: u32, view: &UIView, refresh: Refresh, mtm: MainThreadMarker) {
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
                // SAFETY: pointers come from live retained objects; the runtime retains `target`
                // for the control's lifetime and REFRESH_KEY's address is the unique key.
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
