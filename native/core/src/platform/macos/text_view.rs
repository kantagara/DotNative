use super::*;

// Minimal bindings for AppKit classes whose objc2-app-kit features are not
// enabled. Only NSView/NSControl APIs are used through Deref; everything
// class-specific goes through msg_send with the documented AppKit signatures.
objc2::extern_class!(
    #[unsafe(super(NSView, objc2_app_kit::NSResponder, objc2_foundation::NSObject))]
    #[thread_kind = MainThreadOnly]
    #[name = "NSTextView"]
    pub(super) struct AppKitTextView;
);
pub(super) struct MacTextViewState {
    pub(super) interaction: MacInteractionState,
    /// Non-zero when Return submits (event 9) instead of inserting a newline.
    pub(super) action: Cell<u8>,
}
define_class!(
    #[unsafe(super(AppKitTextView))]
    #[thread_kind=MainThreadOnly]
    #[name="DotNativeMacTextView"]
    #[ivars=MacTextViewState]
    pub(super) struct NativeTextView;
    impl NativeTextView {
        #[unsafe(method(mouseEntered:))]
        fn entered(&self, _event:&objc2_app_kit::NSEvent) {set_hovered(&self.ivars().interaction,true);}
        #[unsafe(method(mouseExited:))]
        fn exited(&self, _event:&objc2_app_kit::NSEvent) {set_hovered(&self.ivars().interaction,false);}
        #[unsafe(method(updateTrackingAreas))]
        fn update_tracking(&self) {
            // SAFETY: `self` is the live receiver of this overridden method and
            //         `updateTrackingAreas` is declared by the superclass with exactly these
            //         argument and return types.
            unsafe { let _:()=msg_send![super(self),updateTrackingAreas]; }
            update_tracking_area(self, &self.ivars().interaction);
        }
        #[unsafe(method(becomeFirstResponder))]
        fn become_first_responder(&self) -> bool {
            // SAFETY: `self` is the live receiver of this overridden method and
            //         `becomeFirstResponder` is declared by the superclass with exactly these
            //         argument and return types.
            let accepted: bool = unsafe { msg_send![super(self), becomeFirstResponder] };
            if accepted { crate::events::emit(self.ivars().interaction.id, 4, 1., String::new()); }
            accepted
        }
        #[unsafe(method(resignFirstResponder))]
        fn resign_first_responder(&self) -> bool {
            // SAFETY: `self` is the live receiver of this overridden method and
            //         `resignFirstResponder` is declared by the superclass with exactly these
            //         argument and return types.
            let accepted: bool = unsafe { msg_send![super(self), resignFirstResponder] };
            if accepted { crate::events::emit(self.ivars().interaction.id, 4, 0., String::new()); }
            accepted
        }
        // Sent for user edits (including IME composition), never for setString:.
        #[unsafe(method(didChangeText))]
        fn did_change_text(&self) {
            // SAFETY: `self` is the live receiver of this overridden method and `didChangeText` is
            //         declared by the superclass with exactly these argument and return types.
            unsafe { let _: () = msg_send![super(self), didChangeText]; }
            let text = self.text();
            crate::platform::text_echo::record(self.ivars().interaction.id, &text);
            crate::events::emit(self.ivars().interaction.id, 2, 0., text);
        }
        #[unsafe(method(insertNewline:))]
        fn insert_newline(&self, sender: Option<&objc2::runtime::AnyObject>) {
            if self.ivars().action.get() != 0 && !self.has_marked_text() {
                crate::events::emit(self.ivars().interaction.id, 9, 0., self.text());
            } else {
                // SAFETY: `insertNewline:` takes one nullable id; `sender` is the
                //         `Option<&AnyObject>` this override received from AppKit.
                unsafe { let _: () = msg_send![super(self), insertNewline: sender]; }
            }
        }
    }
);
impl NativeTextView {
    pub(super) fn make(id: u32, mtm: MainThreadMarker) -> Retained<Self> {
        let allocated = Self::alloc(mtm).set_ivars(MacTextViewState {
            interaction: MacInteractionState {
                id,
                tracking: RefCell::new(None),
                hovered: Cell::new(false),
            },
            action: Cell::new(0),
        });
        let view: Retained<Self> =
            // SAFETY: `allocated` comes from `alloc` with every ivar initialised, so the superclass
            //         designated initialiser `initWithFrame:` is the required next step; it returns
            //         the initialised instance.
            unsafe { msg_send![super(allocated), initWithFrame: CGRect::ZERO] };
        // SAFETY: `view` is the NativeTextView (an NSTextView subclass) just initialised; every
        //         selector below is an NSTextView or NSText property setter taking one BOOL, enum
        //         or size argument of the type passed.
        unsafe {
            let _: () = msg_send![&view, setRichText: false];
            let _: () = msg_send![&view, setImportsGraphics: false];
            let _: () = msg_send![&view, setAllowsUndo: true];
            let _: () = msg_send![&view, setDrawsBackground: false];
            let _: () = msg_send![&view, setHorizontallyResizable: false];
            let _: () = msg_send![&view, setVerticallyResizable: true];
            let _: () = msg_send![&view, setTextContainerInset: CGSize::ZERO];
            let _: () = msg_send![&view, setMaxSize: CGSize::new(1e7, 1e7)];
            let container: Option<Retained<objc2::runtime::AnyObject>> =
                msg_send![&view, textContainer];
            if let Some(container) = container {
                let _: () = msg_send![&container, setLineFragmentPadding: 0.0f64];
                let _: () = msg_send![&container, setWidthTracksTextView: true];
            }
        }
        view.setAutoresizingMask(objc2_app_kit::NSAutoresizingMaskOptions::ViewWidthSizable);
        view
    }
    pub(super) fn text(&self) -> String {
        // SAFETY: `self` is a live NSTextView; `string` takes no arguments and returns a non-null
        //         NSString.
        let text: Retained<NSString> = unsafe { msg_send![self, string] };
        text.to_string()
    }
    pub(super) fn has_marked_text(&self) -> bool {
        // SAFETY: `self` is a live NSTextView; `hasMarkedText` takes no arguments and returns BOOL.
        unsafe { msg_send![self, hasMarkedText] }
    }
    pub(super) fn configure(&self, node: &Node) {
        use objc2_foundation::NSRange;
        self.ivars().action.set(node.text_input.action);
        // Do not replace marked text during IME composition; keep the caret
        // when an edit echoes back through managed state.
        let id = self.ivars().interaction.id;
        if !self.has_marked_text()
            && crate::platform::text_echo::should_apply_for(id, &self.text(), &node.text)
        {
            // SAFETY: `self` is a live NSTextView; `selectedRange` returns an NSRange and
            //         `setString:` takes a live NSString. The restored selection is clamped to the
            //         new UTF-16 length, so `setSelectedRange:` receives an in-bounds range.
            unsafe {
                let selection: NSRange = msg_send![self, selectedRange];
                let _: () = msg_send![self, setString: &*NSString::from_str(&node.text)];
                let length = node.text.encode_utf16().count();
                let start = selection.location.min(length);
                let range = NSRange::new(start, selection.length.min(length - start));
                let _: () = msg_send![self, setSelectedRange: range];
            }
        }
        let foreground = color(node.style.foreground);
        // SAFETY: `self` is a live NSTextView; font, colour and alignment setters take objects that
        //         live for the call (`foreground`, the styled font) or a value of the declared
        //         type, and the spell-check setters take one BOOL.
        unsafe {
            let _: () = msg_send![self, setFont: &*styled_font(node)];
            let _: () = msg_send![self, setTextColor: &*foreground];
            let _: () = msg_send![self, setInsertionPointColor: &*foreground];
            let _: () = msg_send![self, setAlignment: text_alignment(node)];
            let correct = node.text_input.autocorrect();
            let _: () = msg_send![self, setContinuousSpellCheckingEnabled: correct];
            let _: () = msg_send![self, setAutomaticSpellingCorrectionEnabled: correct];
        }
        // NSTextView draws its placeholder through this (long-standing, informal) API.
        let placeholder_selector = sel!(setPlaceholderAttributedString:);
        let view: &NSView = self;
        if objc2_foundation::NSObjectProtocol::respondsToSelector(view, placeholder_selector) {
            let mut placeholder = node.clone();
            placeholder.text = node.control.placeholder.clone();
            let [r, g, b, _] = node.style.foreground;
            placeholder.style.foreground =
                node.text_input.placeholder_color.unwrap_or([r, g, b, 150]);
            placeholder.text_runs = std::sync::Arc::from([]);
            // SAFETY: `self` responds to `setPlaceholderAttributedString:` (checked just above with
            //         `respondsToSelector`), which takes one NSAttributedString that lives for the
            //         call.
            unsafe {
                let _: () = msg_send![self, setPlaceholderAttributedString: &*attributed_text(&placeholder)];
            }
            self.setNeedsDisplay(true);
        }
    }
    pub(super) fn set_enabled(&self, enabled: bool) {
        // SAFETY: `self` is a live NSTextView; `setEditable:` and `setSelectable:` each take one
        //         BOOL.
        unsafe {
            let _: () = msg_send![self, setEditable: enabled];
            let _: () = msg_send![self, setSelectable: enabled];
        }
    }
}
/// Multiline TextField: an NSTextView document inside a borderless NSScrollView.
pub(super) fn multiline_input(
    id: u32,
    mtm: MainThreadMarker,
) -> (Retained<NSView>, Retained<NativeTextView>) {
    let scroll = NSScrollView::initWithFrame(NSScrollView::alloc(mtm), CGRect::ZERO);
    scroll.setDrawsBackground(false);
    scroll.setHasVerticalScroller(true);
    scroll.setHasHorizontalScroller(false);
    scroll.setAutohidesScrollers(true);
    let text = NativeTextView::make(id, mtm);
    scroll.setDocumentView(Some(&text));
    (Retained::into_super(scroll), text)
}
/// Keep the text view at least as tall as the visible area so any click focuses it.
pub(super) fn fit_multiline(scroll: &NSView, text: &NativeTextView) {
    let Some(scroll) = scroll.downcast_ref::<NSScrollView>() else {
        return;
    };
    let visible = scroll.contentSize();
    // SAFETY: `text` is the live NSTextView document view of `scroll`; `setMinSize:` takes one
    //         NSSize.
    unsafe {
        let _: () = msg_send![text, setMinSize: CGSize::new(0., visible.height)];
    }
    let frame = text.frame();
    if frame.size.width != visible.width || frame.size.height < visible.height {
        text.setFrameSize(CGSize::new(
            visible.width,
            frame.size.height.max(visible.height),
        ));
    }
    // SAFETY: `text` is the live NSTextView document view; `sizeToFit` takes no arguments.
    unsafe {
        let _: () = msg_send![text, sizeToFit];
    }
}
