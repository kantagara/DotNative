use super::*;

define_class!(
    #[unsafe(super(NSTextField))]
    #[thread_kind=MainThreadOnly]
    #[name="DotNativeMacTextField"]
    #[ivars=MacInteractionState]
    pub(super) struct NativeField;
    impl NativeField {
        #[unsafe(method(mouseEntered:))]
        fn entered(&self, _event:&objc2_app_kit::NSEvent) {set_hovered(self.ivars(),true);}
        #[unsafe(method(mouseExited:))]
        fn exited(&self, _event:&objc2_app_kit::NSEvent) {set_hovered(self.ivars(),false);}
        #[unsafe(method(updateTrackingAreas))]
        fn update_tracking(&self) {
            // SAFETY: `self` is the live receiver of this overridden method and
            //         `updateTrackingAreas` is declared by the superclass with exactly these
            //         argument and return types.
            unsafe { let _:()=msg_send![super(self),updateTrackingAreas]; }
            update_tracking_area(self, self.ivars());
        }

    }
);
impl NativeField {
    pub(super) fn make(id: u32, mtm: MainThreadMarker) -> Retained<NSTextField> {
        let allocated = Self::alloc(mtm).set_ivars(MacInteractionState {
            id,
            tracking: RefCell::new(None),
            hovered: std::cell::Cell::new(false),
        });
        let field: Retained<Self> =
            // SAFETY: `allocated` comes from `alloc` with every ivar initialised, so the superclass
            //         designated initialiser `initWithFrame:` is the required next step; it returns
            //         the initialised instance.
            unsafe { msg_send![super(allocated),initWithFrame:CGRect::ZERO] };
        Retained::into_super(field)
    }
}
// A single retained delegate handles both normal and secure AppKit editors.
define_class!(
    #[unsafe(super(objc2_foundation::NSObject))]
    #[thread_kind=MainThreadOnly]
    #[name="DotNativeMacFieldEvents"]
    #[ivars=u32]
    pub(super) struct FieldEvents;
    impl FieldEvents {
        #[unsafe(method(controlTextDidChange:))]
        fn changed(&self, notification: &NSNotification) {
            if let Some(field) = notification.object().and_then(|o| o.downcast::<NSTextField>().ok()) {
                let text = field.stringValue().to_string();
                crate::platform::text_echo::record(*self.ivars(), &text);
                crate::events::emit(*self.ivars(), 2, 0., text);
            }
        }
        #[unsafe(method(controlTextDidBeginEditing:))]
        fn focused(&self, _notification: &NSNotification) { crate::events::emit(*self.ivars(),4,1.,String::new()); }
        #[unsafe(method(controlTextDidEndEditing:))]
        fn blurred(&self, _notification: &NSNotification) { crate::events::emit(*self.ivars(),4,0.,String::new()); }
        #[unsafe(method(control:textView:doCommandBySelector:))]
        fn command(&self, field: &NSTextField, _editor: &objc2::runtime::AnyObject, selector: objc2::runtime::Sel) -> bool {
            if selector == sel!(insertNewline:) {
                crate::events::emit(*self.ivars(),9,0.,field.stringValue().to_string()); true
            } else { false }
        }
    }
);
impl FieldEvents {
    pub(super) fn attach(id: u32, field: &NSTextField, mtm: MainThreadMarker) -> Retained<Self> {
        let delegate: Retained<Self> =
            // SAFETY: `Self::alloc(mtm)` allocates on the main thread (proved by `mtm`) and
            //         `set_ivars` initialises the only ivar, so `init` is the valid next step on
            //         the allocated instance.
            unsafe { msg_send![super(Self::alloc(mtm).set_ivars(id)), init] };
        // SAFETY: `field` is a live NSTextField and `delegate` a live FieldEvents implementing the
        //         text-field delegate methods. The delegate reference is unretained, but the caller
        //         (`Entry::field_events`) stores the returned delegate next to the field, so it
        //         outlives the field.
        unsafe {
            let _: () = msg_send![field, setDelegate: &*delegate];
        }
        delegate
    }
}
define_class!(
    #[unsafe(super(NSSwitch))]
    #[thread_kind=MainThreadOnly]
    #[name="DotNativeMacSwitch"]
    #[ivars=MacInteractionState]
    pub(super) struct NativeToggle;
    impl NativeToggle {
        #[unsafe(method(mouseEntered:))]
        fn entered(&self, _event:&objc2_app_kit::NSEvent) {set_hovered(self.ivars(),true);}
        #[unsafe(method(mouseExited:))]
        fn exited(&self, _event:&objc2_app_kit::NSEvent) {set_hovered(self.ivars(),false);}
        #[unsafe(method(mouseDown:))]
        fn mouse_down(&self, event: &objc2_app_kit::NSEvent) {
            // Knob dragging runs a modal tracking loop that swallows mouseExited.
            // SAFETY: `self` is the live receiver of this overridden method and `mouseDown:` is
            //         declared by the superclass with exactly these argument and return types.
            unsafe { let _: () = msg_send![super(self), mouseDown: event]; }
            reconcile_hover(self, self.ivars());
        }
        #[unsafe(method(updateTrackingAreas))]
        fn update_tracking(&self) {
            // SAFETY: `self` is the live receiver of this overridden method and
            //         `updateTrackingAreas` is declared by the superclass with exactly these
            //         argument and return types.
            unsafe { let _:()=msg_send![super(self),updateTrackingAreas]; }
            update_tracking_area(self, self.ivars());
        }
        #[unsafe(method(becomeFirstResponder))]
        fn become_first_responder(&self) -> bool {
            // SAFETY: `self` is the live receiver of this overridden method and
            //         `becomeFirstResponder` is declared by the superclass with exactly these
            //         argument and return types.
            let accepted: bool = unsafe { msg_send![super(self), becomeFirstResponder] };
            if accepted { crate::events::emit(self.ivars().id, 4, 1., String::new()); }
            accepted
        }
        #[unsafe(method(resignFirstResponder))]
        fn resign_first_responder(&self) -> bool {
            // SAFETY: `self` is the live receiver of this overridden method and
            //         `resignFirstResponder` is declared by the superclass with exactly these
            //         argument and return types.
            let accepted: bool = unsafe { msg_send![super(self), resignFirstResponder] };
            if accepted { crate::events::emit(self.ivars().id, 4, 0., String::new()); }
            accepted
        }
        #[unsafe(method(dotnativeValue:))]
        fn changed(&self,_sender:&NSSwitch){crate::events::emit(self.ivars().id,3,if self.state()!=0{1.}else{0.},String::new());}
    }
);
impl NativeToggle {
    pub(super) fn make(id: u32, mtm: MainThreadMarker) -> Retained<NSSwitch> {
        let allocated = Self::alloc(mtm).set_ivars(MacInteractionState {
            id,
            tracking: RefCell::new(None),
            hovered: std::cell::Cell::new(false),
        });
        let view: Retained<Self> =
            // SAFETY: `allocated` comes from `alloc` with every ivar initialised, so the superclass
            //         designated initialiser `initWithFrame:` is the required next step; it returns
            //         the initialised instance.
            unsafe { msg_send![super(allocated),initWithFrame:CGRect::ZERO] };
        // SAFETY: `view` is the live NSControl just initialised; target and action are unretained,
        //         and the target is the view itself, so it cannot outlive its target.
        //         `dotnativeValue:` is implemented by this class.
        unsafe {
            view.setTarget(Some(&view));
            view.setAction(Some(sel!(dotnativeValue:)));
        }
        Retained::into_super(view)
    }
}
define_class!(
    #[unsafe(super(NSButton))]
    #[thread_kind=MainThreadOnly]
    #[name="DotNativeMacRadioButton"]
    #[ivars=MacInteractionState]
    pub(super) struct NativeRadio;
    impl NativeRadio {
        #[unsafe(method(mouseEntered:))]
        fn entered(&self, _event:&objc2_app_kit::NSEvent) {set_hovered(self.ivars(),true);}
        #[unsafe(method(mouseExited:))]
        fn exited(&self, _event:&objc2_app_kit::NSEvent) {set_hovered(self.ivars(),false);}
        #[unsafe(method(mouseDown:))]
        fn mouse_down(&self, event: &objc2_app_kit::NSEvent) {
            // AppKit does not always route the final un-highlight through
            // setHighlighted:, so release the pressed state here explicitly.
            // SAFETY: `self` is the live receiver of this overridden method and `mouseDown:` is
            //         declared by the superclass with exactly these argument and return types.
            unsafe { let _: () = msg_send![super(self), mouseDown: event]; }
            finish_button_tracking(self, self.ivars());
        }
        #[unsafe(method(updateTrackingAreas))]
        fn update_tracking(&self) {
            // SAFETY: `self` is the live receiver of this overridden method and
            //         `updateTrackingAreas` is declared by the superclass with exactly these
            //         argument and return types.
            unsafe { let _:()=msg_send![super(self),updateTrackingAreas]; }
            update_tracking_area(self, self.ivars());
        }
        #[unsafe(method(becomeFirstResponder))]
        fn become_first_responder(&self) -> bool {
            // SAFETY: `self` is the live receiver of this overridden method and
            //         `becomeFirstResponder` is declared by the superclass with exactly these
            //         argument and return types.
            let accepted: bool = unsafe { msg_send![super(self), becomeFirstResponder] };
            if accepted { crate::events::emit(self.ivars().id, 4, 1., String::new()); }
            accepted
        }
        #[unsafe(method(resignFirstResponder))]
        fn resign_first_responder(&self) -> bool {
            // SAFETY: `self` is the live receiver of this overridden method and
            //         `resignFirstResponder` is declared by the superclass with exactly these
            //         argument and return types.
            let accepted: bool = unsafe { msg_send![super(self), resignFirstResponder] };
            if accepted { crate::events::emit(self.ivars().id, 4, 0., String::new()); }
            accepted
        }
        #[unsafe(method(dotnativeSelect:))]
        fn selected(&self, _sender: &NSButton) { crate::events::emit(self.ivars().id, 3, 1., String::new()); }
    }
);
impl NativeRadio {
    pub(super) fn make(id: u32, mtm: MainThreadMarker) -> Retained<NSButton> {
        let allocated = Self::alloc(mtm).set_ivars(MacInteractionState {
            id,
            tracking: RefCell::new(None),
            hovered: std::cell::Cell::new(false),
        });
        let view: Retained<Self> =
            // SAFETY: `allocated` comes from `alloc` with every ivar initialised, so the superclass
            //         designated initialiser `initWithFrame:` is the required next step; it returns
            //         the initialised instance.
            unsafe { msg_send![super(allocated), initWithFrame: CGRect::ZERO] };
        // SAFETY: `view` is the live NSButton just initialised; the cell is retained by the button,
        //         and the target is the view itself, so it cannot outlive its target.
        //         `dotnativeValue:` is implemented by this class.
        unsafe {
            view.setCell(Some(&NativeButtonCell::make(id, mtm)));
            view.setButtonType(objc2_app_kit::NSButtonType::Radio);
            view.setTarget(Some(&view));
            view.setAction(Some(sel!(dotnativeSelect:)));
        }
        Retained::into_super(view)
    }
}
pub(super) fn configure_radio(view: &NSButton, node: &Node) {
    view.setAttributedTitle(&attributed_text(node));
    view.setAlignment(text_alignment(node));
    view.setLineBreakMode(line_break(node));
    view.setFont(Some(&styled_font(node)));
    view.setState(if node.control.value == 1. { 1 } else { 0 });
    view.setContentTintColor(Some(&color(node.style.foreground)));
}
define_class!(
    #[unsafe(super(NSSlider))]
    #[thread_kind=MainThreadOnly]
    #[name="DotNativeMacSlider"]
    #[ivars=MacInteractionState]
    pub(super) struct NativeRange;
    impl NativeRange {
        #[unsafe(method(mouseEntered:))]
        fn entered(&self, _event:&objc2_app_kit::NSEvent) {set_hovered(self.ivars(),true);}
        #[unsafe(method(mouseExited:))]
        fn exited(&self, _event:&objc2_app_kit::NSEvent) {set_hovered(self.ivars(),false);}
        #[unsafe(method(mouseDown:))]
        fn mouse_down(&self, event: &objc2_app_kit::NSEvent) {
            // Knob dragging runs a modal tracking loop that swallows mouseExited.
            // SAFETY: `self` is the live receiver of this overridden method and `mouseDown:` is
            //         declared by the superclass with exactly these argument and return types.
            unsafe { let _: () = msg_send![super(self), mouseDown: event]; }
            reconcile_hover(self, self.ivars());
        }
        #[unsafe(method(updateTrackingAreas))]
        fn update_tracking(&self) {
            // SAFETY: `self` is the live receiver of this overridden method and
            //         `updateTrackingAreas` is declared by the superclass with exactly these
            //         argument and return types.
            unsafe { let _:()=msg_send![super(self),updateTrackingAreas]; }
            update_tracking_area(self, self.ivars());
        }
        #[unsafe(method(becomeFirstResponder))]
        fn become_first_responder(&self) -> bool {
            // SAFETY: `self` is the live receiver of this overridden method and
            //         `becomeFirstResponder` is declared by the superclass with exactly these
            //         argument and return types.
            let accepted: bool = unsafe { msg_send![super(self), becomeFirstResponder] };
            if accepted { crate::events::emit(self.ivars().id, 4, 1., String::new()); }
            accepted
        }
        #[unsafe(method(resignFirstResponder))]
        fn resign_first_responder(&self) -> bool {
            // SAFETY: `self` is the live receiver of this overridden method and
            //         `resignFirstResponder` is declared by the superclass with exactly these
            //         argument and return types.
            let accepted: bool = unsafe { msg_send![super(self), resignFirstResponder] };
            if accepted { crate::events::emit(self.ivars().id, 4, 0., String::new()); }
            accepted
        }
        #[unsafe(method(dotnativeValue:))]
        fn changed(&self,_sender:&NSSlider){crate::events::emit(self.ivars().id,3,self.doubleValue() as f32,String::new());}
    }
);
impl NativeRange {
    pub(super) fn make(id: u32, mtm: MainThreadMarker) -> Retained<NSSlider> {
        let allocated = Self::alloc(mtm).set_ivars(MacInteractionState {
            id,
            tracking: RefCell::new(None),
            hovered: std::cell::Cell::new(false),
        });
        let view: Retained<Self> =
            // SAFETY: `allocated` comes from `alloc` with every ivar initialised, so the superclass
            //         designated initialiser `initWithFrame:` is the required next step; it returns
            //         the initialised instance.
            unsafe { msg_send![super(allocated),initWithFrame:CGRect::ZERO] };
        // SAFETY: `view` is the live control just initialised; the target is the view itself, so it
        //         cannot outlive its target. `dotnativeValue:` is implemented by this class.
        unsafe {
            view.setTarget(Some(&view));
            view.setAction(Some(sel!(dotnativeValue:)));
        }
        Retained::into_super(view)
    }
}
objc2::extern_class!(
    #[unsafe(super(
        objc2_app_kit::NSControl,
        NSView,
        objc2_app_kit::NSResponder,
        objc2_foundation::NSObject
    ))]
    #[thread_kind = MainThreadOnly]
    #[name = "NSSegmentedControl"]
    pub(super) struct AppKitSegmentedControl;
);
define_class!(
    #[unsafe(super(AppKitSegmentedControl))]
    #[thread_kind=MainThreadOnly]
    #[name="DotNativeMacSegmentedNavigation"]
    #[ivars=MacInteractionState]
    pub(super) struct NativeSegments;
    impl NativeSegments {
        #[unsafe(method(mouseEntered:))]
        fn entered(&self, _event:&objc2_app_kit::NSEvent) {set_hovered(self.ivars(),true);}
        #[unsafe(method(mouseExited:))]
        fn exited(&self, _event:&objc2_app_kit::NSEvent) {set_hovered(self.ivars(),false);}
        #[unsafe(method(mouseDown:))]
        fn mouse_down(&self, event: &objc2_app_kit::NSEvent) {
            // Segment tracking is modal and swallows mouseExited.
            // SAFETY: `self` is the live receiver of this overridden method and `mouseDown:` is
            //         declared by the superclass with exactly these argument and return types.
            unsafe { let _: () = msg_send![super(self), mouseDown: event]; }
            reconcile_hover(self, self.ivars());
        }
        #[unsafe(method(updateTrackingAreas))]
        fn update_tracking(&self) {
            // SAFETY: `self` is the live receiver of this overridden method and
            //         `updateTrackingAreas` is declared by the superclass with exactly these
            //         argument and return types.
            unsafe { let _:()=msg_send![super(self),updateTrackingAreas]; }
            update_tracking_area(self, self.ivars());
        }
        #[unsafe(method(dotnativeSelect:))]
        fn selected(&self, _sender: &objc2::runtime::AnyObject) {
            // SAFETY: `self` is the NSSegmentedControl subclass this method runs on;
            //         `selectedSegment` takes no arguments and returns NSInteger, matching `isize`.
            let index: isize = unsafe { msg_send![self, selectedSegment] };
            if index >= 0 { crate::events::emit(self.ivars().id, 3, index as f32, String::new()); }
        }
    }
);
impl NativeSegments {
    pub(super) fn make(id: u32, mtm: MainThreadMarker) -> Retained<objc2_app_kit::NSControl> {
        let allocated = Self::alloc(mtm).set_ivars(MacInteractionState {
            id,
            tracking: RefCell::new(None),
            hovered: Cell::new(false),
        });
        let view: Retained<Self> =
            // SAFETY: `allocated` comes from `alloc` with every ivar initialised, so the superclass
            //         designated initialiser `initWithFrame:` is the required next step; it returns
            //         the initialised instance.
            unsafe { msg_send![super(allocated), initWithFrame: CGRect::ZERO] };
        // SAFETY: `view` is the NSSegmentedControl just initialised; tracking mode takes an
        //         NSUInteger (0 is select-one), distribution an NSInteger (2 is fill-equally), and
        //         the target is the view itself, so it cannot outlive its target.
        //         `dotnativeSelect:` is implemented by this class.
        unsafe {
            // NSSegmentSwitchTrackingSelectOne, NSSegmentDistributionFillEqually.
            let _: () = msg_send![&view, setTrackingMode: 0usize];
            let _: () = msg_send![&view, setSegmentDistribution: 2isize];
            view.setTarget(Some(&view));
            view.setAction(Some(sel!(dotnativeSelect:)));
        }
        Retained::into_super(Retained::into_super(view))
    }
}
/// AppKit has no bottom tab bar; BottomNavigationBar degrades to a segmented control.
pub(super) fn configure_segments(control: &objc2_app_kit::NSControl, node: &Node) {
    const SYMBOLS: [&str; 5] = ["house", "magnifyingglass", "star", "person", "gearshape"];
    let items = &node.bottom_navigation.items;
    // SAFETY: `control` is the live NSSegmentedControl created by `make`; every selector here is an
    //         NSSegmentedControl method taking NSInteger indexes below the segment count set first
    //         (at most 5, validated by the engine), and the label and image arguments are live for
    //         the call.
    unsafe {
        let _: () = msg_send![control, setSegmentCount: items.len() as isize];
        for (index, (icon, label)) in items.iter().enumerate() {
            let image = SYMBOLS.get(*icon as usize).and_then(|name| {
                NSImage::imageWithSystemSymbolName_accessibilityDescription(
                    &NSString::from_str(name),
                    None,
                )
            });
            let _: () = msg_send![control, setLabel: &*NSString::from_str(label), forSegment: index as isize];
            let _: () = msg_send![control, setImage: image.as_deref(), forSegment: index as isize];
        }
        let _: () =
            msg_send![control, setSelectedSegment: node.bottom_navigation.selected as isize];
    }
}
/// `echo_id` is the node id of a live field (None for measurement-only fields).
pub(super) fn configure_field(field: &NSTextField, node: &Node, echo_id: Option<u32>) {
    // The outer view owns the DSL background, padding and corner radius.
    // Disable AppKit's separate bezel/fill, which follows the OS appearance
    // and can otherwise produce a dark inset inside a light themed wrapper.
    field.setEditable(true);
    field.setSelectable(true);
    field.setBezeled(false);
    field.setBordered(false);
    field.setDrawsBackground(false);
    let current = field.stringValue().to_string();
    if current != node.text.as_ref() {
        // Avoid replacing marked text during native IME composition, and never
        // let an older managed echo overwrite text typed since it was sent.
        let editor = field.currentEditor();
        let marked = editor
            .as_ref()
            // SAFETY: `e` is the live field editor returned by `currentEditor`, an NSText that
            //         implements `hasMarkedText` (BOOL return).
            .is_some_and(|e| unsafe { msg_send![e, hasMarkedText] });
        let apply = match echo_id {
            Some(id) => crate::platform::text_echo::should_apply_for(id, &current, &node.text),
            None => true,
        };
        if !marked && apply {
            field.setStringValue(&NSString::from_str(&node.text));
        }
    }
    field.setAlignment(text_alignment(node));
    field.setLineBreakMode(line_break(node));
    field.setMaximumNumberOfLines(max_lines(node));
    field.setPlaceholderString(Some(&NSString::from_str(&node.control.placeholder)));
    field.setFont(Some(&styled_font(node)));
    field.setTextColor(Some(&color(node.style.foreground)));
    if let Some(placeholder_color) = node.text_input.placeholder_color {
        let mut placeholder = node.clone();
        placeholder.text = node.control.placeholder.clone();
        placeholder.style.foreground = placeholder_color;
        field.setPlaceholderAttributedString(Some(&attributed_text(&placeholder)));
    }
    if let Some(editor) = field.currentEditor() {
        // SAFETY: `editor` is the live field editor, which AppKit implements as an NSTextView;
        //         `setAutomaticSpellingCorrectionEnabled:` takes one BOOL.
        unsafe {
            let _: () = msg_send![&editor, setAutomaticSpellingCorrectionEnabled: node.text_input.autocorrect()];
        }
    }
}
pub(super) struct FlippedViewState {
    pub(super) hit_test: Rc<Cell<bool>>,
    pub(super) transform: Cell<Option<objc2_quartz_core::CATransform3D>>,
}
define_class!(
    #[unsafe(super(NSView))]
    #[thread_kind = MainThreadOnly]
    #[name = "DotNativeFlippedView"]
    #[ivars=FlippedViewState]
    pub(super) struct FlippedView;
    impl FlippedView {
        #[unsafe(method_id(hitTest:))]
        fn hit_test(&self, point: CGPoint) -> Option<Retained<NSView>> {
            if self.ivars().hit_test.get() { Some(Retained::into_super(self.retain())) }
            // SAFETY: `self` is the live receiver of this overridden method and `hitTest:` is
            //         declared by the superclass with exactly these argument and return types.
            else { unsafe { msg_send![super(self), hitTest: point] } }
        }
        #[unsafe(method(isFlipped))]
        fn flipped(&self) -> bool { true }
        #[unsafe(method(wantsUpdateLayer))]
        fn wants_update_layer(&self) -> bool { true }
        #[unsafe(method(updateLayer))]
        fn update_layer(&self) { self.restore_transform(); }
        #[unsafe(method(layout))]
        fn layout(&self) {
            // SAFETY: `self` is the live receiver of this overridden method and `layout` is
            //         declared by the superclass with exactly these argument and return types.
            unsafe { let _: () = msg_send![super(self), layout]; }
            self.restore_transform();
        }
        #[unsafe(method_id(accessibilityChildren))]
        fn accessibility_children(&self) -> Option<Retained<objc2_foundation::NSArray>> {
            // SAFETY: `self` is the live receiver of this overridden method and
            //         `accessibilityChildren` is declared by the superclass with exactly these
            //         argument and return types.
            accessibility::children(self).unwrap_or_else(|| unsafe { msg_send![super(self), accessibilityChildren] })
        }
        #[unsafe(method(isAccessibilitySelectorAllowed:))]
        fn accessibility_selector_allowed(&self, selector: objc2::runtime::Sel) -> bool {
            accessibility::selector_allowed(self, selector)
                // SAFETY: `self` is the live receiver of this overridden method and
                //         `isAccessibilitySelectorAllowed:` is declared by the superclass with
                //         exactly these argument and return types.
                .unwrap_or_else(|| unsafe { msg_send![super(self), isAccessibilitySelectorAllowed: selector] })
        }
        #[unsafe(method(accessibilityPerformPress))]
        fn accessibility_press(&self) -> bool {
            accessibility::perform(self, crate::protocol::AccessibilityActions::ACTIVATE, crate::accessibility::event::ACTIVATE)
        }
        #[unsafe(method(accessibilityPerformIncrement))]
        fn accessibility_increment(&self) -> bool {
            accessibility::perform(self, crate::protocol::AccessibilityActions::INCREMENT, crate::accessibility::event::INCREMENT)
        }
        #[unsafe(method(accessibilityPerformDecrement))]
        fn accessibility_decrement(&self) -> bool {
            accessibility::perform(self, crate::protocol::AccessibilityActions::DECREMENT, crate::accessibility::event::DECREMENT)
        }
    }
);
impl FlippedView {
    pub(super) fn set_visual_transform(&self, transform: objc2_quartz_core::CATransform3D) {
        self.ivars().transform.set(Some(transform));
        self.restore_transform();
        // AppKit may recreate/reset a backing layer after the command batch.
        // Reapply our visual transform in its layer update lifecycle as well.
        self.setNeedsDisplay(true);
    }

    pub(super) fn restore_transform(&self) {
        if let (Some(layer), Some(transform)) = (self.layer(), self.ivars().transform.get()) {
            if layer.transform() != transform {
                // AppKit can call this outside our command-batch transaction.
                // Restore the current frame without starting an implicit animation.
                objc2_quartz_core::CATransaction::begin();
                objc2_quartz_core::CATransaction::setDisableActions(true);
                layer.setTransform(transform);
                objc2_quartz_core::CATransaction::commit();
            }
        }
    }

    pub(super) fn make(mtm: MainThreadMarker) -> Retained<NSView> {
        // SAFETY: `allocated` comes from `alloc` with every ivar initialised, so the superclass
        //         designated initialiser `initWithFrame:` is the required next step; it returns the
        //         initialised instance.
        let view: Retained<Self> = unsafe {
            msg_send![super(Self::alloc(mtm).set_ivars(FlippedViewState {
                hit_test: Rc::new(Cell::new(false)),
                transform: Cell::new(None),
            })), initWithFrame: CGRect::ZERO]
        };
        Retained::into_super(view)
    }
}
