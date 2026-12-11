//! Toolbar actions and the replacement back item of a navigation header.
//! All calls below require the main thread, proven by `MainThreadMarker`.
use super::*;

// The navigation item retains each action. Its target is self (UIKit does not
// retain targets); event delivery is queued, never reentrant into managed code.
pub(super) struct ActionIvars {
    page: u32,
    index: usize,
}
/// Index of the replacement back item shown while back is intercepted (opcode 56).
pub(super) const BACK_ACTION: usize = usize::MAX;
define_class!(
    #[unsafe(super(UIBarButtonItem))]
    #[thread_kind=MainThreadOnly]
    #[name="DotNativeToolbarAction"]
    #[ivars=ActionIvars]
    pub(super) struct NativeAction;
    unsafe impl NSObjectProtocol for NativeAction {}
    impl NativeAction {
        #[unsafe(method(dotnativeInvoke:))]
        fn invoke(&self, _sender: &UIBarButtonItem) {
            if self.ivars().index == BACK_ACTION {
                // `page` is the navigation host for the back replacement.
                crate::events::emit(self.ivars().page, 35, 0., String::new());
            } else {
                crate::events::emit(self.ivars().page, 3, self.ivars().index as f32, String::new());
            }
        }
    }
);
impl NativeAction {
    #[allow(clippy::new_ret_no_self)]
    pub(super) fn new(
        page: u32,
        index: usize,
        title: &str,
        mtm: MainThreadMarker,
    ) -> Retained<UIBarButtonItem> {
        let allocated = Self::alloc(mtm).set_ivars(ActionIvars { page, index });
        // SAFETY: `allocated` comes from `alloc` with ivars initialised on the main thread;
        //         `initWithTitle:style:target:action:` is UIBarButtonItem's designated initialiser
        //         and takes a live NSString, an NSInteger style, a nullable target and a selector.
        //         The target set afterwards is the item itself (unretained, so it cannot outlive
        //         its target) and `dotnativeInvoke:` is implemented by this class.
        unsafe {
            let item: Retained<Self> = msg_send![super(allocated), initWithTitle: &*NSString::from_str(title), style: 0isize, target: std::ptr::null::<objc2::runtime::AnyObject>(), action: None::<objc2::runtime::Sel>];
            let _: () = msg_send![&item, setTarget: &*item];
            let _: () = msg_send![&item, setAction: sel!(dotnativeInvoke:)];
            Retained::into_super(item)
        }
    }

    /// Replaces UIKit's back button, which would pop without asking managed code.
    pub(super) fn back(navigation: u32, mtm: MainThreadMarker) -> Retained<UIBarButtonItem> {
        let allocated = Self::alloc(mtm).set_ivars(ActionIvars {
            page: navigation,
            index: BACK_ACTION,
        });
        // SAFETY: `systemImageNamed:` is a UIImage class method taking one live NSString and
        //         returning an optional retained UIImage; the item constructors below take that
        //         image or fall back to a title, each with a live target that is the item itself.
        unsafe {
            let image: Option<Retained<objc2_ui_kit::UIImage>> = msg_send![
                objc2::class!(UIImage),
                systemImageNamed: &*NSString::from_str("chevron.backward")
            ];
            let item: Retained<Self> = match image {
                Some(image) => {
                    msg_send![super(allocated), initWithImage: &*image, style: 0isize, target: std::ptr::null::<objc2::runtime::AnyObject>(), action: None::<objc2::runtime::Sel>]
                }
                None => {
                    msg_send![super(allocated), initWithTitle: &*NSString::from_str("Back"), style: 0isize, target: std::ptr::null::<objc2::runtime::AnyObject>(), action: None::<objc2::runtime::Sel>]
                }
            };
            let _: () = msg_send![&item, setTarget: &*item];
            let _: () = msg_send![&item, setAction: sel!(dotnativeInvoke:)];
            let _: () = msg_send![&item, setAccessibilityLabel: &*NSString::from_str("Back")];
            Retained::into_super(item)
        }
    }
}
