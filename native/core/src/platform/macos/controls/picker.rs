use super::*;

objc2::extern_class!(
    #[unsafe(super(NSButton, NSControl, NSView, NSResponder, NSObject))]
    #[thread_kind = MainThreadOnly]
    #[name = "NSPopUpButton"]
    pub(super) struct AppKitPopUpButton;
);
pub(super) struct PickerState {
    pub(super) id: u32,
    /// 1 while a placeholder item occupies index 0.
    pub(super) offset: Cell<isize>,
}
define_class!(
    #[unsafe(super(AppKitPopUpButton, NSButton, NSControl, NSView, NSResponder, NSObject))]
    #[thread_kind = MainThreadOnly]
    #[name = "DotNativeMacPicker"]
    #[ivars = PickerState]
    pub(super) struct NativePicker;
    impl NativePicker {
        #[unsafe(method(dotnativeSelect:))]
        fn selected(&self, _sender: Option<&AnyObject>) {
            // SAFETY: `self` is the NSPopUpButton subclass this action runs on;
            //         `indexOfSelectedItem` takes no arguments and returns NSInteger, matching
            //         `isize`.
            let index: isize = unsafe { msg_send![self, indexOfSelectedItem] };
            let value = index - self.ivars().offset.get();
            if value >= 0 {
                nc::emit_picker(self.ivars().id, value as i32);
            }
        }
    }
);
impl NativePicker {
    pub(super) fn make(id: u32, mtm: MainThreadMarker) -> Retained<Self> {
        let allocated = Self::alloc(mtm).set_ivars(PickerState {
            id,
            offset: Cell::new(0),
        });
        let view: Retained<Self> =
            // SAFETY: `allocated` comes from `alloc` with ivars initialised;
            //         `initWithFrame:pullsDown:` is NSPopUpButton's designated initialiser and
            //         takes a CGRect and a BOOL.
            unsafe { msg_send![super(allocated), initWithFrame: CGRect::ZERO, pullsDown: false] };
        // SAFETY: `view` is the live NSPopUpButton just initialised; the target is the view itself,
        //         so it cannot outlive its target, and `dotnativeSelect:` is implemented by this
        //         class.
        unsafe {
            view.setTarget(Some(&view));
            view.setAction(Some(sel!(dotnativeSelect:)));
        }
        view
    }
}
pub(super) fn configure_picker(view: &AppKitPopUpButton, node: &Node, state: Option<&PickerState>) {
    let spec = node.widget.picker().cloned().unwrap_or(nc::PickerSpec {
        selected: -1,
        style: 0,
        placeholder: "".into(),
        items: std::sync::Arc::from([]),
    });
    // SAFETY: `view` is the live NSPopUpButton passed by the caller and `menu` its live NSMenu;
    //         `addItemWithTitle:action:keyEquivalent:` takes live NSStrings and a null action, and
    //         the selected index was validated against the item count at decode and is shifted by
    //         the placeholder row.
    unsafe {
        let _: () = msg_send![view, removeAllItems];
        let menu: Retained<AnyObject> = msg_send![view, menu];
        let empty = NSString::from_str("");
        let add = |title: &str| {
            let _: Option<Retained<AnyObject>> = msg_send![&*menu, addItemWithTitle: &*NSString::from_str(title), action: None::<objc2::runtime::Sel>, keyEquivalent: &*empty];
        };
        let offset = if spec.selected < 0 { 1 } else { 0 };
        if offset == 1 {
            add(&spec.placeholder);
        }
        for item in spec.items.iter() {
            add(item);
        }
        if let Some(state) = state {
            state.offset.set(offset);
        }
        let _: () = msg_send![view, selectItemAtIndex: spec.selected.max(-1) as isize + offset];
    }
}
