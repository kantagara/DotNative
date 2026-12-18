//! All calls below require the main thread, proven by `MainThreadMarker`.
use super::*;
use objc2::runtime::AnyObject;
use objc2_foundation::NSRange;
use objc2_ui_kit::{
    UITextContentTypeEmailAddress, UITextContentTypeNewPassword, UITextContentTypeOneTimeCode,
    UITextContentTypePassword, UITextContentTypeUsername, UITextView,
};

pub(super) fn traits(field: &AnyObject, node: &Node) {
    let input = node.text_input;
    // SAFETY: Each `transmute` turns `objc_msgSend` into a function type that is exactly the C ABI
    //         of the Objective-C method it is called for (BOOL, NSInteger or object arguments, BOOL
    //         return), and every call passes a live UITextField or UITextView on the main thread;
    //         the enum values were validated at decode, so they index the tables in range. The
    //         call-by-call reasoning is below.
    unsafe {
        // UIKit forwards optional UITextInputTraits accessors. objc2's debug
        // verifier requires a concrete Method and rejects legitimate forwarded
        // messages. Keep the exact UIKit ABI here; all other view calls stay typed.
        // SAFETY: each pointer is objc_msgSend called with exactly the C signature
        // of the Objective-C method it is used for, which is the arm64/x86_64 ABI
        // for that message: `- (BOOL)isSecureTextEntry`,
        // `- (void)setSecureTextEntry:(BOOL)`, `- (void)setXxx:(NSInteger)` for the
        // enum setters (keyboard, return key, capitalization, correction, spell
        // check) and `- (void)setTextContentType:(NSString * _Nullable)`. The
        // receiver is a live UITextField/UITextView and this runs on the main thread.
        let set_bool: unsafe extern "C-unwind" fn(
            *const AnyObject,
            objc2::runtime::Sel,
            objc2::runtime::Bool,
        ) = std::mem::transmute(objc2::ffi::objc_msgSend as *const ());
        let set_integer: unsafe extern "C-unwind" fn(
            *const AnyObject,
            objc2::runtime::Sel,
            NSInteger,
        ) = std::mem::transmute(objc2::ffi::objc_msgSend as *const ());
        let set_string: unsafe extern "C-unwind" fn(
            *const AnyObject,
            objc2::runtime::Sel,
            *const NSString,
        ) = std::mem::transmute(objc2::ffi::objc_msgSend as *const ());
        let get_bool: unsafe extern "C-unwind" fn(
            *const AnyObject,
            objc2::runtime::Sel,
        ) -> objc2::runtime::Bool = std::mem::transmute(objc2::ffi::objc_msgSend as *const ());
        if get_bool(field, sel!(isSecureTextEntry)).as_bool() != input.password() {
            set_bool(
                field,
                sel!(setSecureTextEntry:),
                objc2::runtime::Bool::new(input.password()),
            );
        }
        let keyboard: NSInteger = if input.password() {
            0
        } else {
            [0, 7, 4, 8, 5, 3][input.keyboard as usize]
        };
        let action: NSInteger = [0, 9, 4, 6, 7, 1][input.action as usize];
        let capitalization: NSInteger = if input.password() {
            0
        } else {
            [0, 2, 1, 3][input.capitalization as usize]
        };
        let correction: NSInteger = if input.autocorrect() { 2 } else { 1 };
        let content: Option<&NSString> = match input.autofill {
            1 => Some(UITextContentTypeUsername),
            2 => Some(UITextContentTypePassword),
            3 => Some(UITextContentTypeNewPassword),
            4 => Some(UITextContentTypeEmailAddress),
            5 => Some(UITextContentTypeOneTimeCode),
            _ => None,
        };
        set_integer(field, sel!(setKeyboardType:), keyboard);
        set_integer(field, sel!(setReturnKeyType:), action);
        set_integer(field, sel!(setAutocapitalizationType:), capitalization);
        set_integer(field, sel!(setAutocorrectionType:), correction);
        set_integer(field, sel!(setSpellCheckingType:), correction);
        set_string(
            field,
            sel!(setTextContentType:),
            content.map_or(std::ptr::null(), |s| s as *const NSString),
        );
    }
}

pub(super) struct MultilineIvars {
    id: u32,
    action: Cell<u8>,
    placeholder: Retained<UILabel>,
}
define_class!(
    #[unsafe(super(UITextView))]
    #[thread_kind=MainThreadOnly]
    #[name="DotNativeTextView"]
    #[ivars=MultilineIvars]
    pub(super) struct NativeTextView;
    impl NativeTextView {
        #[unsafe(method(textViewDidChange:))]
        fn changed(&self, _sender: &UITextView) {
            self.ivars().placeholder.setHidden(!self.text().is_empty());
            let text = self.text().to_string();
            crate::platform::text_echo::record(self.ivars().id, &text);
            crate::events::emit(self.ivars().id, 2, 0., text);
        }
        #[unsafe(method(textViewDidBeginEditing:))]
        fn focused(&self, _sender: &UITextView) { crate::events::emit(self.ivars().id, 4, 1., String::new()); }
        #[unsafe(method(textViewDidEndEditing:))]
        fn blurred(&self, _sender: &UITextView) { crate::events::emit(self.ivars().id, 4, 0., String::new()); }
        #[unsafe(method(textView:shouldChangeTextInRange:replacementText:))]
        fn should_change(&self, _sender: &UITextView, _range: NSRange, text: &NSString) -> bool {
            // SAFETY: `self` is the UITextView subclass this delegate callback runs on;
            //         `markedTextRange` is a plain getter returning an optional UITextRange.
            let marked: Option<Retained<AnyObject>> = unsafe { msg_send![self, markedTextRange] };
            if self.ivars().action.get() != 0 && text.to_string() == "\n" && marked.is_none() {
                crate::events::emit(self.ivars().id, 9, 0., self.text().to_string());
                false
            } else { true }
        }
        #[unsafe(method(layoutSubviews))]
        fn layout_subviews(&self) {
            // SAFETY: `self` is the live receiver of this overridden method and `layoutSubviews` is
            //         declared by the superclass with exactly these argument and return types.
            unsafe { let _: () = msg_send![super(self), layoutSubviews]; }
            let inset = self.textContainerInset();
            let label = &self.ivars().placeholder;
            let width = (self.bounds().size.width - inset.left - inset.right).max(0.);
            let height = label.sizeThatFits(CGSize::new(width, CGFloat::MAX)).height;
            label.setFrame(CGRect::new(CGPoint::new(inset.left, inset.top), CGSize::new(width, height)));
        }
    }
);
impl NativeTextView {
    pub(super) fn new(id: u32, mtm: MainThreadMarker) -> Retained<Self> {
        let label = UILabel::initWithFrame(UILabel::alloc(mtm), CGRect::ZERO);
        label.setNumberOfLines(0);
        label.setUserInteractionEnabled(false);
        // SAFETY: `label` is the live UILabel created above; `setIsAccessibilityElement:` takes one
        //         BOOL.
        unsafe {
            let _: () = msg_send![&label, setIsAccessibilityElement: false];
        }
        let allocated = Self::alloc(mtm).set_ivars(MultilineIvars {
            id,
            action: Cell::new(0),
            placeholder: label,
        });
        let view: Retained<Self> =
            // SAFETY: `allocated` comes from `alloc` with every ivar initialised, so the superclass
            //         designated initialiser `initWithFrame:` is the required next step; it returns
            //         the initialised instance.
            unsafe { msg_send![super(allocated), initWithFrame: CGRect::ZERO] };
        // SAFETY: `view` is the live UITextView just initialised and is its own delegate (it
        //         implements the protocol), so the unretained delegate cannot outlive it.
        unsafe {
            let _: () = msg_send![&view, setDelegate: &*view];
        }
        view.addSubview(&view.ivars().placeholder);
        view
    }
    pub(super) fn configure(&self, node: &Node) {
        let id = self.ivars().id;
        configure(self, node, (id != 0).then_some(id));
        self.ivars().action.set(node.text_input.action);
        let [left, top, right, bottom] = node.padding().map(CGFloat::from);
        self.setTextContainerInset(UIEdgeInsets {
            top,
            left,
            bottom,
            right,
        });
        let label = &self.ivars().placeholder;
        label.setText(Some(&NSString::from_str(&node.control.placeholder)));
        // SAFETY: `label` is the live UILabel owned by this view and the font is a live UIFont that
        //         lives for the call.
        unsafe {
            label.setFont(Some(&styled_font(node)));
        }
        // SAFETY: `label` is the live UILabel owned by this view and the colour is a live UIColor
        //         that lives for the call.
        unsafe {
            label.setTextColor(Some(&color(node.text_input.placeholder_color.unwrap_or([
                node.style.foreground[0],
                node.style.foreground[1],
                node.style.foreground[2],
                150,
            ]))));
        }
        label.setTextAlignment(text_alignment(node));
        label.setHidden(!self.text().is_empty());
        self.setNeedsLayout();
    }
}
#[allow(deprecated)] // selectedRange is available on every supported iOS version.
pub(super) fn configure(view: &UITextView, node: &Node, echo_id: Option<u32>) {
    traits(view, node);
    // SAFETY: `view` is a live UITextInput and `markedTextRange` is a plain getter returning an
    //         optional UITextRange.
    let marked: Option<Retained<AnyObject>> = unsafe { msg_send![view, markedTextRange] };
    let current = view.text().to_string();
    let apply = marked.is_none()
        && match echo_id {
            Some(id) => crate::platform::text_echo::should_apply_for(id, &current, &node.text),
            None => current != *node.text,
        };
    if apply {
        let selection = view.selectedRange();
        view.setText(Some(&NSString::from_str(&node.text)));
        let length = node.text.encode_utf16().count();
        let start = selection.location.min(length);
        view.setSelectedRange(NSRange::new(start, selection.length.min(length - start)));
    }
    view.setFont(Some(&styled_font(node)));
    view.setTextColor(Some(&color(node.style.foreground)));
    view.setTextAlignment(text_alignment(node));
    view.setTextContainerInset(UIEdgeInsets {
        top: 0.,
        left: 0.,
        bottom: 0.,
        right: 0.,
    });
    // SAFETY: `view` is a live UITextView; `textContainer` is a plain getter returning a retained
    //         NSTextContainer whose `setLineFragmentPadding:` takes one CGFloat.
    unsafe {
        let container: Retained<AnyObject> = msg_send![view, textContainer];
        let _: () = msg_send![&container, setLineFragmentPadding: 0.0 as CGFloat];
    }
}
