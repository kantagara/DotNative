//! The UIKit control subclasses (text field, switch, slider, button, label,
//! radio) and the per-kind view factory. All calls below require the main
//! thread, proven by `MainThreadMarker`.
use super::*;
pub(super) struct InputIvars {
    pub(super) id: u32,
    pub(super) padding: Cell<[CGFloat; 4]>,
}
define_class!(
    #[unsafe(super(UITextField))]
    #[thread_kind=MainThreadOnly]
    #[name="DotNativeTextField"]
    #[ivars=InputIvars]
    pub(super) struct NativeTextField;
    impl NativeTextField {
        #[unsafe(method(dotnativeHover:))]
        fn hover(&self, recognizer: &objc2_ui_kit::UIHoverGestureRecognizer) { let state=recognizer.state(); if state==objc2_ui_kit::UIGestureRecognizerState::Began || state==objc2_ui_kit::UIGestureRecognizerState::Ended || state==objc2_ui_kit::UIGestureRecognizerState::Cancelled {crate::events::emit(self.ivars().id,8,if state==objc2_ui_kit::UIGestureRecognizerState::Began {1.}else{0.},String::new());} }
        #[unsafe(method(dotnativeText:))]
        fn changed(&self,_sender:&UITextField){let text=self.text().map(|s|s.to_string()).unwrap_or_default();crate::platform::text_echo::record(self.ivars().id,&text);crate::events::emit(self.ivars().id,2,0.,text);}
        #[unsafe(method(dotnativeFocus:))]
        fn focused(&self,_sender:&UITextField){crate::events::emit(self.ivars().id,4,1.,String::new());}
        #[unsafe(method(dotnativeBlur:))]
        fn blurred(&self,_sender:&UITextField){crate::events::emit(self.ivars().id,4,0.,String::new());}
        #[unsafe(method(dotnativeSubmit:))]
        fn submitted(&self,_sender:&UITextField){crate::events::emit(self.ivars().id,9,0.,self.text().map(|s|s.to_string()).unwrap_or_default());}
        #[unsafe(method(textRectForBounds:))]
        fn text_rect(&self,bounds:CGRect)->CGRect {inset(bounds,self.ivars().padding.get())}
        #[unsafe(method(editingRectForBounds:))]
        fn editing_rect(&self,bounds:CGRect)->CGRect {inset(bounds,self.ivars().padding.get())}
    }
);
impl NativeTextField {
    pub(super) fn new(id: u32, mtm: MainThreadMarker) -> Retained<Self> {
        let allocated = Self::alloc(mtm).set_ivars(InputIvars {
            id,
            padding: Cell::new([0.; 4]),
        });
        let field: Retained<Self> =
            // SAFETY: `allocated` comes from `alloc` with every ivar initialised, so the superclass
            //         designated initialiser `initWithFrame:` is the required next step; it returns
            //         the initialised instance.
            unsafe { msg_send![super(allocated),initWithFrame:CGRect::ZERO] };
        // SAFETY: `field` is the live UITextField just initialised; the target is the field itself
        //         (unretained, so it cannot outlive its target) and `dotnativeText:` is implemented
        //         by this class.
        unsafe {
            field.addTarget_action_forControlEvents(
                Some(&field),
                sel!(dotnativeText:),
                UIControlEvents::EditingChanged,
            );
            field.addTarget_action_forControlEvents(
                Some(&field),
                sel!(dotnativeSubmit:),
                UIControlEvents::EditingDidEndOnExit,
            );
            field.addTarget_action_forControlEvents(
                Some(&field),
                sel!(dotnativeFocus:),
                UIControlEvents::EditingDidBegin,
            );
            field.addTarget_action_forControlEvents(
                Some(&field),
                sel!(dotnativeBlur:),
                UIControlEvents::EditingDidEnd,
            );
        }
        attach_hover(&field);
        field
    }
}
define_class!(
    #[unsafe(super(UISwitch))]
    #[thread_kind=MainThreadOnly]
    #[name="DotNativeSwitch"]
    #[ivars=u32]
    pub(super) struct NativeSwitch;
    impl NativeSwitch {
        #[unsafe(method(dotnativeHover:))]
        fn hover(&self, recognizer: &objc2_ui_kit::UIHoverGestureRecognizer) { let state=recognizer.state(); if state==objc2_ui_kit::UIGestureRecognizerState::Began || state==objc2_ui_kit::UIGestureRecognizerState::Ended || state==objc2_ui_kit::UIGestureRecognizerState::Cancelled {crate::events::emit(*self.ivars(),8,if state==objc2_ui_kit::UIGestureRecognizerState::Began {1.}else{0.},String::new());} }
        #[unsafe(method(becomeFirstResponder))]
        fn become_first_responder(&self) -> bool {
            // SAFETY: `self` is the live receiver of this overridden method and
            //         `becomeFirstResponder` is declared by the superclass with exactly these
            //         argument and return types.
            let accepted: bool = unsafe { msg_send![super(self), becomeFirstResponder] };
            if accepted { crate::events::emit(*self.ivars(), 4, 1., String::new()); }
            accepted
        }
        #[unsafe(method(resignFirstResponder))]
        fn resign_first_responder(&self) -> bool {
            // SAFETY: `self` is the live receiver of this overridden method and
            //         `resignFirstResponder` is declared by the superclass with exactly these
            //         argument and return types.
            let accepted: bool = unsafe { msg_send![super(self), resignFirstResponder] };
            if accepted { crate::events::emit(*self.ivars(), 4, 0., String::new()); }
            accepted
        }
        #[unsafe(method(dotnativeValue:))]
        fn changed(&self,_sender:&UISwitch){crate::events::emit(*self.ivars(),3,if self.isOn(){1.}else{0.},String::new());}
    }
);
impl NativeSwitch {
    pub(super) fn new(id: u32, mtm: MainThreadMarker) -> Retained<Self> {
        let allocated = Self::alloc(mtm).set_ivars(id);
        let view: Retained<Self> =
            // SAFETY: `allocated` comes from `alloc` with every ivar initialised, so the superclass
            //         designated initialiser `initWithFrame:` is the required next step; it returns
            //         the initialised instance.
            unsafe { msg_send![super(allocated),initWithFrame:CGRect::ZERO] };
        // SAFETY: `view` is the live UIControl just initialised; the target is the view itself
        //         (unretained, so it cannot outlive its target) and `dotnativeValue:` is
        //         implemented by this class.
        unsafe {
            view.addTarget_action_forControlEvents(
                Some(&view),
                sel!(dotnativeValue:),
                UIControlEvents::ValueChanged,
            );
        }
        attach_hover(&view);
        view
    }
}
define_class!(
    #[unsafe(super(UISlider))]
    #[thread_kind=MainThreadOnly]
    #[name="DotNativeSlider"]
    #[ivars=u32]
    pub(super) struct NativeSlider;
    impl NativeSlider {
        #[unsafe(method(dotnativeHover:))]
        fn hover(&self, recognizer: &objc2_ui_kit::UIHoverGestureRecognizer) { let state=recognizer.state(); if state==objc2_ui_kit::UIGestureRecognizerState::Began || state==objc2_ui_kit::UIGestureRecognizerState::Ended || state==objc2_ui_kit::UIGestureRecognizerState::Cancelled {crate::events::emit(*self.ivars(),8,if state==objc2_ui_kit::UIGestureRecognizerState::Began {1.}else{0.},String::new());} }
        #[unsafe(method(becomeFirstResponder))]
        fn become_first_responder(&self) -> bool {
            // SAFETY: `self` is the live receiver of this overridden method and
            //         `becomeFirstResponder` is declared by the superclass with exactly these
            //         argument and return types.
            let accepted: bool = unsafe { msg_send![super(self), becomeFirstResponder] };
            if accepted { crate::events::emit(*self.ivars(), 4, 1., String::new()); }
            accepted
        }
        #[unsafe(method(resignFirstResponder))]
        fn resign_first_responder(&self) -> bool {
            // SAFETY: `self` is the live receiver of this overridden method and
            //         `resignFirstResponder` is declared by the superclass with exactly these
            //         argument and return types.
            let accepted: bool = unsafe { msg_send![super(self), resignFirstResponder] };
            if accepted { crate::events::emit(*self.ivars(), 4, 0., String::new()); }
            accepted
        }
        #[unsafe(method(dotnativeValue:))]
        fn changed(&self,_sender:&UISlider){crate::events::emit(*self.ivars(),3,self.value(),String::new());}
    }
);
impl NativeSlider {
    pub(super) fn new(id: u32, mtm: MainThreadMarker) -> Retained<Self> {
        let allocated = Self::alloc(mtm).set_ivars(id);
        let view: Retained<Self> =
            // SAFETY: `allocated` comes from `alloc` with every ivar initialised, so the superclass
            //         designated initialiser `initWithFrame:` is the required next step; it returns
            //         the initialised instance.
            unsafe { msg_send![super(allocated),initWithFrame:CGRect::ZERO] };
        // SAFETY: `view` is the live UIControl just initialised; the target is the view itself
        //         (unretained, so it cannot outlive its target) and `dotnativeValue:` is
        //         implemented by this class.
        unsafe {
            view.addTarget_action_forControlEvents(
                Some(&view),
                sel!(dotnativeValue:),
                UIControlEvents::ValueChanged,
            );
        }
        attach_hover(&view);
        view
    }
}
/// `echo_id` is the node id of a live field (None for measurement-only fields).
pub(super) fn configure_field(field: &UITextField, node: &Node, echo_id: Option<u32>) {
    text_input::traits(field, node);
    // Do not disturb the field editor/IME when an edit echoes back through State,
    // and never let an older echo overwrite text the user has typed since: on a
    // secure field UIKit would also clear everything on the next keystroke.
    let current = field.text().map(|s| s.to_string()).unwrap_or_default();
    let marked: Option<Retained<objc2::runtime::AnyObject>> =
        // SAFETY: `field` is a live UITextInput and `markedTextRange` is a plain getter returning
        //         an optional UITextRange.
        unsafe { msg_send![field, markedTextRange] };
    let apply = marked.is_none()
        && match echo_id {
            Some(id) => crate::platform::text_echo::should_apply_for(id, &current, &node.text),
            None => current != *node.text,
        };
    if apply {
        field.setText(Some(&NSString::from_str(&node.text)));
    }
    field.setAttributedPlaceholder(None);
    field.setPlaceholder(Some(&NSString::from_str(&node.control.placeholder)));
    if let Some(hint_color) = node.text_input.placeholder_color {
        use objc2::AnyThread;
        use objc2_foundation::{NSMutableAttributedString, NSRange};
        use objc2_ui_kit::{NSFontAttributeName, NSForegroundColorAttributeName};
        let text = NSString::from_str(&node.control.placeholder);
        let hint =
            NSMutableAttributedString::initWithString(NSMutableAttributedString::alloc(), &text);
        let range = NSRange::new(0, text.length());
        // SAFETY: `hint` is a live NSMutableAttributedString and `range` covers exactly its UTF-16
        //         length; the colour value has the class its attribute key requires.
        unsafe {
            hint.addAttribute_value_range(
                NSForegroundColorAttributeName,
                &color(hint_color),
                range,
            );
            hint.addAttribute_value_range(NSFontAttributeName, &styled_font(node), range);
        }
        field.setAttributedPlaceholder(Some(&hint));
    }
    field.setFont(Some(&styled_font(node)));
    field.setTextColor(Some(&color(node.style.foreground)));
    field.setTextAlignment(text_alignment(node));
}

pub(super) fn attach_hover(view: &UIView) {
    // SAFETY: `view` is a live UIView on the main thread and the new recognizer is added to that
    //         same view, so the unretained target cannot outlive it; `dotnativeHover:` is
    //         implemented by this class.
    unsafe {
        let hover = objc2_ui_kit::UIHoverGestureRecognizer::initWithTarget_action(
            objc2_ui_kit::UIHoverGestureRecognizer::alloc(view.mtm()),
            Some(view),
            Some(sel!(dotnativeHover:)),
        );
        hover.setCancelsTouchesInView(false);
        view.addGestureRecognizer(&hover);
    }
}
pub(super) struct ButtonIvars {
    pub(super) id: u32,
}

define_class!(
    // UIKit keeps an unretained target. Using the button itself avoids a separate
    // target lifetime and cannot create a retain cycle.
    #[unsafe(super(UIButton))]
    #[thread_kind = MainThreadOnly]
    #[name = "DotNativeButton"]
    #[ivars = ButtonIvars]
    pub(super) struct NativeButton;
    impl NativeButton {
        #[unsafe(method(dotnativeClick:))]
        fn clicked(&self, _sender: &UIButton) { crate::events::enqueue(self.ivars().id); }
        #[unsafe(method(becomeFirstResponder))]
        // SAFETY: `self` is the live receiver of this overridden method and `becomeFirstResponder`
        //         is declared by the superclass with exactly these argument and return types.
        fn become_first_responder(&self) -> bool { let ok:bool=unsafe{msg_send![super(self),becomeFirstResponder]}; if ok {crate::events::emit(self.ivars().id,4,1.,String::new());} ok }
        #[unsafe(method(resignFirstResponder))]
        // SAFETY: `self` is the live receiver of this overridden method and `resignFirstResponder`
        //         is declared by the superclass with exactly these argument and return types.
        fn resign_first_responder(&self) -> bool { let ok:bool=unsafe{msg_send![super(self),resignFirstResponder]}; if ok {crate::events::emit(self.ivars().id,4,0.,String::new());} ok }
        #[unsafe(method(dotnativeHover:))]
        fn hover(&self, recognizer: &objc2_ui_kit::UIHoverGestureRecognizer) { let state=recognizer.state(); if state==objc2_ui_kit::UIGestureRecognizerState::Began || state==objc2_ui_kit::UIGestureRecognizerState::Ended || state==objc2_ui_kit::UIGestureRecognizerState::Cancelled {crate::events::emit(self.ivars().id,8,if state==objc2_ui_kit::UIGestureRecognizerState::Began {1.}else{0.},String::new());} }
        #[unsafe(method(setHighlighted:))]
        fn set_highlighted(&self, highlighted: bool) {
            // UIKit owns touch tracking, including drag-out and cancellation, and
            // repeats setHighlighted: during touch moves. Report transitions only
            // so press/release events stay balanced.
            let changed = self.isHighlighted() != highlighted;
            // SAFETY: `self` is the live receiver of this overridden method and `setHighlighted:`
            //         is declared by the superclass with exactly these argument and return types.
            unsafe { let _: () = msg_send![super(self), setHighlighted: highlighted]; }
            if changed { crate::events::emit(self.ivars().id,7,if highlighted {1.} else {0.},String::new()); }
        }
    }
);
impl NativeButton {
    pub(super) fn new(id: u32, mtm: MainThreadMarker) -> Retained<Self> {
        let allocated = Self::alloc(mtm).set_ivars(ButtonIvars { id });
        // SAFETY: UIButton initializer and exact target/action signature. The
        // receiver remains alive for as long as UIKit can deliver its action.
        let button: Retained<Self> =
            unsafe { msg_send![super(allocated), initWithFrame: CGRect::ZERO] };
        // SAFETY: `button` is the live UIButton just initialised; the target is the button itself
        //         (unretained, so it cannot outlive its target) and `dotnativeClick:` is
        //         implemented by this class.
        unsafe {
            button.addTarget_action_forControlEvents(
                Some(&button),
                sel!(dotnativeClick:),
                UIControlEvents::TouchUpInside,
            );
        }
        attach_hover(&button);
        button
    }
}

#[derive(Default)]
pub(super) struct LabelIvars {
    pub(super) padding: Cell<[CGFloat; 4]>,
}

define_class!(
    // SAFETY: UILabel permits subclassing. These signatures match UIKit exactly.
    // No Send/Sync implementations: allocation, access and destruction stay on main.
    #[unsafe(super(UILabel))]
    #[thread_kind = MainThreadOnly]
    #[name = "DotNativePaddedLabel"]
    #[ivars = LabelIvars]
    pub(super) struct PaddedLabel;
    impl PaddedLabel {
        #[unsafe(method(textRectForBounds:limitedToNumberOfLines:))]
        fn text_rect(&self, bounds: CGRect, lines: NSInteger) -> CGRect {
            let p = self.ivars().padding.get();
            let inner = inset(bounds, p);
            // SAFETY: exact UILabel method signature, valid receiver and CGRect.
            let rect: CGRect = unsafe { msg_send![super(self), textRectForBounds: inner, limitedToNumberOfLines: lines] };
            CGRect::new(CGPoint::new(rect.origin.x-p[0], rect.origin.y-p[1]), CGSize::new(rect.size.width+p[0]+p[2],rect.size.height+p[1]+p[3]))
        }
        #[unsafe(method(drawTextInRect:))]
        fn draw_text(&self, rect: CGRect) {
            let rect = inset(rect, self.ivars().padding.get());
            // SAFETY: exact UILabel drawTextInRect: signature; UIKit calls on main.
            unsafe { let _: () = msg_send![super(self), drawTextInRect: rect]; }
        }
    }
);
impl PaddedLabel {
    pub(super) fn new(mtm: MainThreadMarker) -> Retained<Self> {
        let allocated = Self::alloc(mtm).set_ivars(LabelIvars::default());
        // SAFETY: UILabel's designated initializer; initialized Rust ivars live
        // with the retained subclass and are dropped by objc2 on deallocation.
        unsafe { msg_send![super(allocated), initWithFrame: CGRect::ZERO] }
    }
}
pub(super) fn inset(rect: CGRect, p: [CGFloat; 4]) -> CGRect {
    CGRect::new(
        CGPoint::new(rect.origin.x + p[0], rect.origin.y + p[1]),
        CGSize::new(
            (rect.size.width - p[0] - p[2]).max(0.),
            (rect.size.height - p[1] - p[3]).max(0.),
        ),
    )
}
define_class!(
    #[unsafe(super(UIButton))]
    #[thread_kind=MainThreadOnly]
    #[name="DotNativeRadioButton"]
    #[ivars=u32]
    pub(super) struct NativeRadio;
    impl NativeRadio {
        #[unsafe(method(dotnativeHover:))]
        fn hover(&self, recognizer: &objc2_ui_kit::UIHoverGestureRecognizer) { let state=recognizer.state(); if state==objc2_ui_kit::UIGestureRecognizerState::Began || state==objc2_ui_kit::UIGestureRecognizerState::Ended || state==objc2_ui_kit::UIGestureRecognizerState::Cancelled {crate::events::emit(*self.ivars(),8,if state==objc2_ui_kit::UIGestureRecognizerState::Began {1.}else{0.},String::new());} }
        #[unsafe(method(becomeFirstResponder))]
        fn become_first_responder(&self) -> bool {
            // SAFETY: `self` is the live receiver of this overridden method and
            //         `becomeFirstResponder` is declared by the superclass with exactly these
            //         argument and return types.
            let accepted: bool = unsafe { msg_send![super(self), becomeFirstResponder] };
            if accepted { crate::events::emit(*self.ivars(), 4, 1., String::new()); }
            accepted
        }
        #[unsafe(method(resignFirstResponder))]
        fn resign_first_responder(&self) -> bool {
            // SAFETY: `self` is the live receiver of this overridden method and
            //         `resignFirstResponder` is declared by the superclass with exactly these
            //         argument and return types.
            let accepted: bool = unsafe { msg_send![super(self), resignFirstResponder] };
            if accepted { crate::events::emit(*self.ivars(), 4, 0., String::new()); }
            accepted
        }
        #[unsafe(method(dotnativeSelect:))]
        fn select(&self, _sender:&UIButton) {
            if !self.isSelected() { crate::events::emit(*self.ivars(), 3, 1., String::new()); }
        }
        #[unsafe(method(setHighlighted:))]
        fn highlighted(&self, value: bool) {
            let changed = self.isHighlighted() != value;
            // SAFETY: `self` is the live receiver of this overridden method and `setHighlighted:`
            //         is declared by the superclass with exactly these argument and return types.
            unsafe { let _: () = msg_send![super(self), setHighlighted: value]; }
            if changed { crate::events::emit(*self.ivars(), 7, if value {1.} else {0.}, String::new()); }
        }
    }
);
impl NativeRadio {
    pub(super) fn new(id: u32, mtm: MainThreadMarker) -> Retained<Self> {
        let allocated = Self::alloc(mtm).set_ivars(id);
        let control: Retained<Self> =
            // SAFETY: `allocated` comes from `alloc` with every ivar initialised, so the superclass
            //         designated initialiser `initWithFrame:` is the required next step; it returns
            //         the initialised instance.
            unsafe { msg_send![super(allocated), initWithFrame: CGRect::ZERO] };
        // SAFETY: `control` is the live UIControl just initialised; the target is the control
        //         itself (unretained, so it cannot outlive its target) and `dotnativeSelect:` is
        //         implemented by this class.
        unsafe {
            control.addTarget_action_forControlEvents(
                Some(&control),
                sel!(dotnativeSelect:),
                UIControlEvents::TouchUpInside,
            );
        }
        attach_hover(&control);
        control
    }
}
#[allow(deprecated)]
pub(super) fn configure_radio(control: &UIButton, node: &Node, padding: [CGFloat; 4]) {
    configure_button(control, node, padding);
    // The indicator is an SF Symbol image, never a character in the label.
    control.setImage_forState(
        UIImage::systemImageNamed(&NSString::from_str("circle")).as_deref(),
        UIControlState::Normal,
    );
    control.setImage_forState(
        UIImage::systemImageNamed(&NSString::from_str("circle.inset.filled")).as_deref(),
        UIControlState::Selected,
    );
    control.setSelected(node.control.value == 1.);
    control.setTitleEdgeInsets(UIEdgeInsets {
        top: 0.,
        left: 8.,
        bottom: 0.,
        right: -8.,
    });
    control.setContentEdgeInsets(UIEdgeInsets {
        top: padding[1],
        left: padding[0],
        bottom: padding[3],
        right: padding[2] + 8.,
    });
    // UIButton contributes the Button role; Selected is reflected by UIKit's
    // accessibility implementation through the real UIControl selected state.
}
pub(super) fn create_view(id: u32, node: &Node, mtm: MainThreadMarker) -> Retained<UIView> {
    let kind = node.kind;
    let view = match kind {
        Kind::TextField if node.text_input.multiline() => {
            Retained::into_super(Retained::into_super(Retained::into_super(
                text_input::NativeTextView::new(id, mtm),
            )))
        }
        Kind::ScrollView if node.virtual_list => collection::NativeCollection::new(id, mtm)
            .into_super()
            .into_super()
            .into_super(),
        Kind::ScrollView => {
            Retained::into_super(Retained::into_super(scroll::NativeScroll::new(id, mtm)))
        }
        Kind::TextField => Retained::into_super(Retained::into_super(Retained::into_super(
            NativeTextField::new(id, mtm),
        ))),
        Kind::RadioButton => Retained::into_super(Retained::into_super(Retained::into_super(
            NativeRadio::new(id, mtm),
        ))),
        Kind::Switch => Retained::into_super(Retained::into_super(Retained::into_super(
            NativeSwitch::new(id, mtm),
        ))),
        Kind::Slider => Retained::into_super(Retained::into_super(Retained::into_super(
            NativeSlider::new(id, mtm),
        ))),
        Kind::Image | Kind::Icon => Retained::into_super(UIImageView::initWithFrame(
            UIImageView::alloc(mtm),
            CGRect::ZERO,
        )),
        Kind::BottomNavigationBar => Retained::into_super(Retained::into_super(
            bottom_navigation::NativeTabBar::new(id, mtm),
        )),
        Kind::Navigation => Retained::into_super(navigation::NavigationView::new(id, mtm)),
        Kind::PlatformView => {
            let slot = UIView::initWithFrame(UIView::alloc(mtm), CGRect::ZERO);
            slot.setClipsToBounds(true);
            slot
        }
        Kind::VStack
        | Kind::DesktopNavigation
        | Kind::NavigationPage
        | Kind::NavigationHeader
        | Kind::ModalHost => accessibility::AccessibleView::create(mtm),
        Kind::Text => Retained::into_super(Retained::into_super(PaddedLabel::new(mtm))),
        Kind::Button => Retained::into_super(Retained::into_super(Retained::into_super(
            NativeButton::new(id, mtm),
        ))),
        Kind::Picker | Kind::DatePicker | Kind::WebView => controls::create(id, kind, mtm),
    };
    // Taffy owns managed frames. UIScrollView must still resize its UIKit-owned
    // children (including large-title chrome on iOS 26). Managed children have
    // no autoresizing mask, so they remain under Taffy control.
    view.setAutoresizingMask(UIViewAutoresizing::None);
    view.setAutoresizesSubviews(kind == Kind::ScrollView || kind == Kind::PlatformView);
    view
}
