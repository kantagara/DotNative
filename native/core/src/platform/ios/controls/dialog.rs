//! Alert, confirm and prompt dialogs presented from the top view controller.
//! All calls below require the main thread, proven by `MainThreadMarker`.
use super::*;

pub(super) struct DialogIvars {
    request: u32,
}
define_class!(
    #[unsafe(super(NSObject))]
    #[thread_kind=MainThreadOnly]
    #[name="DotNativeDialogDelegate"]
    #[ivars=DialogIvars]
    pub(super) struct DialogDelegate;
    impl DialogDelegate {
        // Popover action sheets can be dismissed by tapping outside them.
        #[unsafe(method(presentationControllerDidDismiss:))]
        fn dismissed(&self, _controller: &AnyObject) {
            finish_dialog(self.ivars().request, nc::DIALOG_DISMISSED, "");
        }
    }
);

pub(super) type OpenDialog = (Retained<UIAlertController>, Retained<DialogDelegate>);
thread_local! {
    static DIALOGS: RefCell<HashMap<u32, OpenDialog>> = RefCell::new(HashMap::new());
}

pub(super) fn finish_dialog(request: u32, index: f32, text: &str) {
    let open = DIALOGS.with(|d| d.borrow_mut().remove(&request).is_some());
    if open {
        nc::emit_dialog(request, index, text);
    }
}

pub(super) fn top_controller(host: &UIView) -> Option<Retained<UIViewController>> {
    let mut top = host.window()?.rootViewController()?;
    while let Some(next) = top.presentedViewController() {
        if next.isBeingDismissed() {
            break;
        }
        top = next;
    }
    Some(top)
}

pub(super) fn show_dialog(dialog: Dialog, host: &UIView, anchor: Option<Retained<UIView>>) {
    let mtm = host.mtm();
    let request = dialog.request;
    let Some(presenter) = top_controller(host) else {
        nc::emit_dialog(request, nc::DIALOG_DISMISSED, "");
        return;
    };
    let optional = |text: &str| (!text.is_empty()).then(|| ns(text));
    let sheet = dialog.style == 1;
    let alert = UIAlertController::alertControllerWithTitle_message_preferredStyle(
        optional(&dialog.title).as_deref(),
        optional(&dialog.message).as_deref(),
        if sheet {
            UIAlertControllerStyle::ActionSheet
        } else {
            UIAlertControllerStyle::Alert
        },
        mtm,
    );
    if dialog.input {
        let placeholder = ns(&dialog.placeholder);
        let initial = ns(&dialog.initial);
        let secure = dialog.secure;
        let configure = RcBlock::new(move |field: NonNull<UITextField>| {
            // SAFETY: UIKit passes a live, non-null UITextField to the configuration handler.
            let field = unsafe { field.as_ref() };
            field.setPlaceholder(Some(&placeholder));
            field.setText(Some(&initial));
            field.setSecureTextEntry(secure);
        });
        alert.addTextFieldWithConfigurationHandler(Some(&configure));
    }
    let weak = Weak::from_retained(&alert);
    for (index, button) in dialog.buttons.iter().enumerate() {
        let weak = weak.clone();
        let handler = RcBlock::new(move |_action: NonNull<UIAlertAction>| {
            let text = weak
                .load()
                .and_then(|alert| alert.textFields())
                .and_then(|fields| fields.firstObject())
                .and_then(|field| field.text())
                .map(|text| text.to_string())
                .unwrap_or_default();
            finish_dialog(request, index as f32, &text);
        });
        let style = match button.role {
            nc::ROLE_CANCEL => UIAlertActionStyle::Cancel,
            nc::ROLE_DESTRUCTIVE => UIAlertActionStyle::Destructive,
            _ => UIAlertActionStyle::Default,
        };
        let action = UIAlertAction::actionWithTitle_style_handler(
            Some(&ns(&button.label)),
            style,
            Some(&handler),
            mtm,
        );
        alert.addAction(&action);
    }
    if let Some(popover) = alert.popoverPresentationController() {
        // Required on iPad: anchor to the node, or center on the root view.
        let source = anchor.clone().unwrap_or_else(|| host.retain());
        let bounds = source.bounds();
        let rect = if anchor.is_some() {
            bounds
        } else {
            CGRect::new(
                CGPoint::new(bounds.size.width / 2., bounds.size.height / 2.),
                CGSize::ZERO,
            )
        };
        // SAFETY: `popover` is the live UIPopoverPresentationController of the alert and `source` a
        //         live UIView that lives for the call; the setters take a UIView, a CGRect and an
        //         NSUInteger arrow-direction mask.
        unsafe {
            let _: () = msg_send![&popover, setSourceView: &*source];
            let _: () = msg_send![&popover, setSourceRect: rect];
            if anchor.is_none() {
                let _: () = msg_send![&popover, setPermittedArrowDirections: 0usize];
            }
        }
    }
    let delegate = {
        let allocated = DialogDelegate::alloc(mtm).set_ivars(DialogIvars { request });
        // SAFETY: `allocated` comes from `alloc` with the ivar set on the main thread, so `init` is
        //         the valid next step and returns the initialised delegate.
        let delegate: Retained<DialogDelegate> = unsafe { msg_send![super(allocated), init] };
        delegate
    };
    if sheet {
        if let Some(controller) = alert.presentationController() {
            // SAFETY: `controller` is the live presentation controller of `alert` and `delegate` a
            //         live object that `DIALOGS` retains next to the alert, so the weak delegate
            //         outlives the presentation; `setDelegate:` takes one object.
            unsafe {
                let _: () = msg_send![&controller, setDelegate: &*delegate];
            }
        }
    }
    DIALOGS.with(|d| d.borrow_mut().insert(request, (alert.clone(), delegate)));
    let presented = RcBlock::new(move || {
        if DIALOGS.with(|d| d.borrow().contains_key(&request)) {
            nc::emit_dialog(request, nc::DIALOG_PRESENTED, "");
        }
    });
    presenter.presentViewController_animated_completion(&alert, true, Some(&presented));
}

pub(super) fn dismiss_dialog(request: u32) {
    let Some((alert, _)) = DIALOGS.with(|d| d.borrow_mut().remove(&request)) else {
        return;
    };
    if alert.presentingViewController().is_some() {
        alert.dismissViewControllerAnimated_completion(true, None);
    }
}
