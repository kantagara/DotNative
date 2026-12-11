//! AppKit renderer. Flipped wrapper views give Taffy top-left logical coordinates.
//! Each leaf contains a real AppKit control; padding belongs to its wrapper.
mod controls;
mod gestures;
mod modal;
mod navigation;
mod scroll;
#[cfg(feature = "dev-host")]
mod virtual_list_smoke;
#[cfg(feature = "dev-host")]
pub use virtual_list_smoke::run_virtual_list_smoke;
mod accessibility;
#[path = "ios/sf_symbols.rs"]
mod sf_symbols;
mod sidebar;
mod toolbar;
use crate::{AvailableSpace, Engine, Error, Kind, Measure, Node, Result, Size};
use objc2::{
    define_class, msg_send,
    rc::{autoreleasepool, Retained},
    sel, DefinedClass, MainThreadMarker, MainThreadOnly, Message,
};
use objc2_app_kit::{
    NSAppearanceCustomization, NSButton, NSColor, NSFont, NSLineBreakMode, NSTextField, NSView,
};
use objc2_core_foundation::{CGPoint, CGRect, CGSize};
use objc2_foundation::NSString;
use std::{
    cell::{Cell, RefCell},
    collections::{HashMap, HashSet},
    rc::Rc,
};

use objc2::AnyThread;
use objc2_app_kit::{NSImage, NSImageScaling, NSImageView, NSScrollView, NSSlider, NSSwitch};
use objc2_foundation::{NSData, NSNotification};
define_class!(
    #[unsafe(super(NSTextField))]
    #[thread_kind=MainThreadOnly]
    #[name="DotNativeMacTextField"]
    #[ivars=MacInteractionState]
    struct NativeField;
    impl NativeField {
        #[unsafe(method(mouseEntered:))]
        fn entered(&self, _event:&objc2_app_kit::NSEvent) {set_hovered(self.ivars(),true);}
        #[unsafe(method(mouseExited:))]
        fn exited(&self, _event:&objc2_app_kit::NSEvent) {set_hovered(self.ivars(),false);}
        #[unsafe(method(updateTrackingAreas))]
        fn update_tracking(&self) {
            unsafe { let _:()=msg_send![super(self),updateTrackingAreas]; }
            update_tracking_area(self, self.ivars());
        }

    }
);
impl NativeField {
    fn make(id: u32, mtm: MainThreadMarker) -> Retained<NSTextField> {
        let allocated = Self::alloc(mtm).set_ivars(MacInteractionState {
            id,
            tracking: RefCell::new(None),
            hovered: std::cell::Cell::new(false),
        });
        let field: Retained<Self> =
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
    struct FieldEvents;
    impl FieldEvents {
        #[unsafe(method(controlTextDidChange:))]
        fn changed(&self, notification: &NSNotification) {
            if let Some(field) = notification.object().and_then(|o| o.downcast::<NSTextField>().ok()) {
                let text = field.stringValue().to_string();
                super::text_echo::record(*self.ivars(), &text);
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
    fn attach(id: u32, field: &NSTextField, mtm: MainThreadMarker) -> Retained<Self> {
        let delegate: Retained<Self> =
            unsafe { msg_send![super(Self::alloc(mtm).set_ivars(id)), init] };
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
    struct NativeToggle;
    impl NativeToggle {
        #[unsafe(method(mouseEntered:))]
        fn entered(&self, _event:&objc2_app_kit::NSEvent) {set_hovered(self.ivars(),true);}
        #[unsafe(method(mouseExited:))]
        fn exited(&self, _event:&objc2_app_kit::NSEvent) {set_hovered(self.ivars(),false);}
        #[unsafe(method(mouseDown:))]
        fn mouse_down(&self, event: &objc2_app_kit::NSEvent) {
            // Knob dragging runs a modal tracking loop that swallows mouseExited.
            unsafe { let _: () = msg_send![super(self), mouseDown: event]; }
            reconcile_hover(self, self.ivars());
        }
        #[unsafe(method(updateTrackingAreas))]
        fn update_tracking(&self) {
            unsafe { let _:()=msg_send![super(self),updateTrackingAreas]; }
            update_tracking_area(self, self.ivars());
        }
        #[unsafe(method(becomeFirstResponder))]
        fn become_first_responder(&self) -> bool {
            let accepted: bool = unsafe { msg_send![super(self), becomeFirstResponder] };
            if accepted { crate::events::emit(self.ivars().id, 4, 1., String::new()); }
            accepted
        }
        #[unsafe(method(resignFirstResponder))]
        fn resign_first_responder(&self) -> bool {
            let accepted: bool = unsafe { msg_send![super(self), resignFirstResponder] };
            if accepted { crate::events::emit(self.ivars().id, 4, 0., String::new()); }
            accepted
        }
        #[unsafe(method(dotnativeValue:))]
        fn changed(&self,_sender:&NSSwitch){crate::events::emit(self.ivars().id,3,if self.state()!=0{1.}else{0.},String::new());}
    }
);
impl NativeToggle {
    fn make(id: u32, mtm: MainThreadMarker) -> Retained<NSSwitch> {
        let allocated = Self::alloc(mtm).set_ivars(MacInteractionState {
            id,
            tracking: RefCell::new(None),
            hovered: std::cell::Cell::new(false),
        });
        let view: Retained<Self> =
            unsafe { msg_send![super(allocated),initWithFrame:CGRect::ZERO] };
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
    struct NativeRadio;
    impl NativeRadio {
        #[unsafe(method(mouseEntered:))]
        fn entered(&self, _event:&objc2_app_kit::NSEvent) {set_hovered(self.ivars(),true);}
        #[unsafe(method(mouseExited:))]
        fn exited(&self, _event:&objc2_app_kit::NSEvent) {set_hovered(self.ivars(),false);}
        #[unsafe(method(mouseDown:))]
        fn mouse_down(&self, event: &objc2_app_kit::NSEvent) {
            // AppKit does not always route the final un-highlight through
            // setHighlighted:, so release the pressed state here explicitly.
            unsafe { let _: () = msg_send![super(self), mouseDown: event]; }
            finish_button_tracking(self, self.ivars());
        }
        #[unsafe(method(updateTrackingAreas))]
        fn update_tracking(&self) {
            unsafe { let _:()=msg_send![super(self),updateTrackingAreas]; }
            update_tracking_area(self, self.ivars());
        }
        #[unsafe(method(becomeFirstResponder))]
        fn become_first_responder(&self) -> bool {
            let accepted: bool = unsafe { msg_send![super(self), becomeFirstResponder] };
            if accepted { crate::events::emit(self.ivars().id, 4, 1., String::new()); }
            accepted
        }
        #[unsafe(method(resignFirstResponder))]
        fn resign_first_responder(&self) -> bool {
            let accepted: bool = unsafe { msg_send![super(self), resignFirstResponder] };
            if accepted { crate::events::emit(self.ivars().id, 4, 0., String::new()); }
            accepted
        }
        #[unsafe(method(dotnativeSelect:))]
        fn selected(&self, _sender: &NSButton) { crate::events::emit(self.ivars().id, 3, 1., String::new()); }
    }
);
impl NativeRadio {
    fn make(id: u32, mtm: MainThreadMarker) -> Retained<NSButton> {
        let allocated = Self::alloc(mtm).set_ivars(MacInteractionState {
            id,
            tracking: RefCell::new(None),
            hovered: std::cell::Cell::new(false),
        });
        let view: Retained<Self> =
            unsafe { msg_send![super(allocated), initWithFrame: CGRect::ZERO] };
        unsafe {
            view.setCell(Some(&NativeButtonCell::make(id, mtm)));
            view.setButtonType(objc2_app_kit::NSButtonType::Radio);
            view.setTarget(Some(&view));
            view.setAction(Some(sel!(dotnativeSelect:)));
        }
        Retained::into_super(view)
    }
}
fn configure_radio(view: &NSButton, node: &Node) {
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
    struct NativeRange;
    impl NativeRange {
        #[unsafe(method(mouseEntered:))]
        fn entered(&self, _event:&objc2_app_kit::NSEvent) {set_hovered(self.ivars(),true);}
        #[unsafe(method(mouseExited:))]
        fn exited(&self, _event:&objc2_app_kit::NSEvent) {set_hovered(self.ivars(),false);}
        #[unsafe(method(mouseDown:))]
        fn mouse_down(&self, event: &objc2_app_kit::NSEvent) {
            // Knob dragging runs a modal tracking loop that swallows mouseExited.
            unsafe { let _: () = msg_send![super(self), mouseDown: event]; }
            reconcile_hover(self, self.ivars());
        }
        #[unsafe(method(updateTrackingAreas))]
        fn update_tracking(&self) {
            unsafe { let _:()=msg_send![super(self),updateTrackingAreas]; }
            update_tracking_area(self, self.ivars());
        }
        #[unsafe(method(becomeFirstResponder))]
        fn become_first_responder(&self) -> bool {
            let accepted: bool = unsafe { msg_send![super(self), becomeFirstResponder] };
            if accepted { crate::events::emit(self.ivars().id, 4, 1., String::new()); }
            accepted
        }
        #[unsafe(method(resignFirstResponder))]
        fn resign_first_responder(&self) -> bool {
            let accepted: bool = unsafe { msg_send![super(self), resignFirstResponder] };
            if accepted { crate::events::emit(self.ivars().id, 4, 0., String::new()); }
            accepted
        }
        #[unsafe(method(dotnativeValue:))]
        fn changed(&self,_sender:&NSSlider){crate::events::emit(self.ivars().id,3,self.doubleValue() as f32,String::new());}
    }
);
impl NativeRange {
    fn make(id: u32, mtm: MainThreadMarker) -> Retained<NSSlider> {
        let allocated = Self::alloc(mtm).set_ivars(MacInteractionState {
            id,
            tracking: RefCell::new(None),
            hovered: std::cell::Cell::new(false),
        });
        let view: Retained<Self> =
            unsafe { msg_send![super(allocated),initWithFrame:CGRect::ZERO] };
        unsafe {
            view.setTarget(Some(&view));
            view.setAction(Some(sel!(dotnativeValue:)));
        }
        Retained::into_super(view)
    }
}
// Minimal bindings for AppKit classes whose objc2-app-kit features are not
// enabled. Only NSView/NSControl APIs are used through Deref; everything
// class-specific goes through msg_send with the documented AppKit signatures.
objc2::extern_class!(
    #[unsafe(super(NSView, objc2_app_kit::NSResponder, objc2_foundation::NSObject))]
    #[thread_kind = MainThreadOnly]
    #[name = "NSTextView"]
    struct AppKitTextView;
);
objc2::extern_class!(
    #[unsafe(super(
        objc2_app_kit::NSControl,
        NSView,
        objc2_app_kit::NSResponder,
        objc2_foundation::NSObject
    ))]
    #[thread_kind = MainThreadOnly]
    #[name = "NSSegmentedControl"]
    struct AppKitSegmentedControl;
);

struct MacTextViewState {
    interaction: MacInteractionState,
    /// Non-zero when Return submits (event 9) instead of inserting a newline.
    action: Cell<u8>,
}
define_class!(
    #[unsafe(super(AppKitTextView))]
    #[thread_kind=MainThreadOnly]
    #[name="DotNativeMacTextView"]
    #[ivars=MacTextViewState]
    struct NativeTextView;
    impl NativeTextView {
        #[unsafe(method(mouseEntered:))]
        fn entered(&self, _event:&objc2_app_kit::NSEvent) {set_hovered(&self.ivars().interaction,true);}
        #[unsafe(method(mouseExited:))]
        fn exited(&self, _event:&objc2_app_kit::NSEvent) {set_hovered(&self.ivars().interaction,false);}
        #[unsafe(method(updateTrackingAreas))]
        fn update_tracking(&self) {
            unsafe { let _:()=msg_send![super(self),updateTrackingAreas]; }
            update_tracking_area(self, &self.ivars().interaction);
        }
        #[unsafe(method(becomeFirstResponder))]
        fn become_first_responder(&self) -> bool {
            let accepted: bool = unsafe { msg_send![super(self), becomeFirstResponder] };
            if accepted { crate::events::emit(self.ivars().interaction.id, 4, 1., String::new()); }
            accepted
        }
        #[unsafe(method(resignFirstResponder))]
        fn resign_first_responder(&self) -> bool {
            let accepted: bool = unsafe { msg_send![super(self), resignFirstResponder] };
            if accepted { crate::events::emit(self.ivars().interaction.id, 4, 0., String::new()); }
            accepted
        }
        // Sent for user edits (including IME composition), never for setString:.
        #[unsafe(method(didChangeText))]
        fn did_change_text(&self) {
            unsafe { let _: () = msg_send![super(self), didChangeText]; }
            let text = self.text();
            super::text_echo::record(self.ivars().interaction.id, &text);
            crate::events::emit(self.ivars().interaction.id, 2, 0., text);
        }
        #[unsafe(method(insertNewline:))]
        fn insert_newline(&self, sender: Option<&objc2::runtime::AnyObject>) {
            if self.ivars().action.get() != 0 && !self.has_marked_text() {
                crate::events::emit(self.ivars().interaction.id, 9, 0., self.text());
            } else {
                unsafe { let _: () = msg_send![super(self), insertNewline: sender]; }
            }
        }
    }
);
impl NativeTextView {
    fn make(id: u32, mtm: MainThreadMarker) -> Retained<Self> {
        let allocated = Self::alloc(mtm).set_ivars(MacTextViewState {
            interaction: MacInteractionState {
                id,
                tracking: RefCell::new(None),
                hovered: Cell::new(false),
            },
            action: Cell::new(0),
        });
        let view: Retained<Self> =
            unsafe { msg_send![super(allocated), initWithFrame: CGRect::ZERO] };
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
    fn text(&self) -> String {
        let text: Retained<NSString> = unsafe { msg_send![self, string] };
        text.to_string()
    }
    fn has_marked_text(&self) -> bool {
        unsafe { msg_send![self, hasMarkedText] }
    }
    fn configure(&self, node: &Node) {
        use objc2_foundation::NSRange;
        self.ivars().action.set(node.text_input.action);
        // Do not replace marked text during IME composition; keep the caret
        // when an edit echoes back through managed state.
        let id = self.ivars().interaction.id;
        if !self.has_marked_text()
            && super::text_echo::should_apply_for(id, &self.text(), &node.text)
        {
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
            unsafe {
                let _: () = msg_send![self, setPlaceholderAttributedString: &*attributed_text(&placeholder)];
            }
            self.setNeedsDisplay(true);
        }
    }
    fn set_enabled(&self, enabled: bool) {
        unsafe {
            let _: () = msg_send![self, setEditable: enabled];
            let _: () = msg_send![self, setSelectable: enabled];
        }
    }
}
/// Multiline TextField: an NSTextView document inside a borderless NSScrollView.
fn multiline_input(id: u32, mtm: MainThreadMarker) -> (Retained<NSView>, Retained<NativeTextView>) {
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
fn fit_multiline(scroll: &NSView, text: &NativeTextView) {
    let Some(scroll) = scroll.downcast_ref::<NSScrollView>() else {
        return;
    };
    let visible = scroll.contentSize();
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
    unsafe {
        let _: () = msg_send![text, sizeToFit];
    }
}

define_class!(
    #[unsafe(super(AppKitSegmentedControl))]
    #[thread_kind=MainThreadOnly]
    #[name="DotNativeMacSegmentedNavigation"]
    #[ivars=MacInteractionState]
    struct NativeSegments;
    impl NativeSegments {
        #[unsafe(method(mouseEntered:))]
        fn entered(&self, _event:&objc2_app_kit::NSEvent) {set_hovered(self.ivars(),true);}
        #[unsafe(method(mouseExited:))]
        fn exited(&self, _event:&objc2_app_kit::NSEvent) {set_hovered(self.ivars(),false);}
        #[unsafe(method(mouseDown:))]
        fn mouse_down(&self, event: &objc2_app_kit::NSEvent) {
            // Segment tracking is modal and swallows mouseExited.
            unsafe { let _: () = msg_send![super(self), mouseDown: event]; }
            reconcile_hover(self, self.ivars());
        }
        #[unsafe(method(updateTrackingAreas))]
        fn update_tracking(&self) {
            unsafe { let _:()=msg_send![super(self),updateTrackingAreas]; }
            update_tracking_area(self, self.ivars());
        }
        #[unsafe(method(dotnativeSelect:))]
        fn selected(&self, _sender: &objc2::runtime::AnyObject) {
            let index: isize = unsafe { msg_send![self, selectedSegment] };
            if index >= 0 { crate::events::emit(self.ivars().id, 3, index as f32, String::new()); }
        }
    }
);
impl NativeSegments {
    fn make(id: u32, mtm: MainThreadMarker) -> Retained<objc2_app_kit::NSControl> {
        let allocated = Self::alloc(mtm).set_ivars(MacInteractionState {
            id,
            tracking: RefCell::new(None),
            hovered: Cell::new(false),
        });
        let view: Retained<Self> =
            unsafe { msg_send![super(allocated), initWithFrame: CGRect::ZERO] };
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
fn configure_segments(control: &objc2_app_kit::NSControl, node: &Node) {
    const SYMBOLS: [&str; 5] = ["house", "magnifyingglass", "star", "person", "gearshape"];
    let items = &node.bottom_navigation.items;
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
pub(super) fn decoded_image(node: &Node) -> Result<Retained<NSImage>> {
    let image = if node.kind == Kind::Icon {
        Some(icon_image(&node.text))
    } else {
        NSImage::initWithData(NSImage::alloc(), &NSData::with_bytes(&node.image))
    };
    let image = image.ok_or(Error::Measurement("AppKit could not decode image"))?;
    if !node.background_image.is_empty()
        && unsafe {
            image
                .CGImageForProposedRect_context_hints(std::ptr::null_mut(), None, None)
                .is_none()
        }
    {
        return Err(Error::Measurement(
            "AppKit could not rasterize background image",
        ));
    }
    if node.kind == Kind::Image {
        image.setTemplate(node.image_tint.is_some());
    }
    Ok(image)
}
/// Resolve a DSL icon name to an SF Symbol. Unknown names degrade to a
/// placeholder symbol (or an empty image) with a one-time warning.
fn icon_image(name: &str) -> Retained<NSImage> {
    let symbol = |name: &str| {
        NSImage::imageWithSystemSymbolName_accessibilityDescription(&NSString::from_str(name), None)
    };
    if let Some(image) = sf_symbols::candidates(name)
        .iter()
        .find_map(|candidate| symbol(candidate))
    {
        return image;
    }
    sf_symbols::warn_once(&format!("icon:{name}"), || {
        format!("unknown icon {name:?} has no SF Symbol on macOS; showing a placeholder")
    });
    symbol(sf_symbols::PLACEHOLDER_SYMBOL)
        .unwrap_or_else(|| NSImage::initWithSize(NSImage::alloc(), CGSize::new(16., 16.)))
}
/// `echo_id` is the node id of a live field (None for measurement-only fields).
fn configure_field(field: &NSTextField, node: &Node, echo_id: Option<u32>) {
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
            .is_some_and(|e| unsafe { msg_send![e, hasMarkedText] });
        let apply = match echo_id {
            Some(id) => super::text_echo::should_apply_for(id, &current, &node.text),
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
        unsafe {
            let _: () = msg_send![&editor, setAutomaticSpellingCorrectionEnabled: node.text_input.autocorrect()];
        }
    }
}

struct FlippedViewState {
    hit_test: Rc<Cell<bool>>,
    transform: Cell<Option<objc2_quartz_core::CATransform3D>>,
}
define_class!(
    #[unsafe(super(NSView))]
    #[thread_kind = MainThreadOnly]
    #[name = "DotNativeFlippedView"]
    #[ivars=FlippedViewState]
    struct FlippedView;
    impl FlippedView {
        #[unsafe(method_id(hitTest:))]
        fn hit_test(&self, point: CGPoint) -> Option<Retained<NSView>> {
            if self.ivars().hit_test.get() { Some(Retained::into_super(self.retain())) }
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
            unsafe { let _: () = msg_send![super(self), layout]; }
            self.restore_transform();
        }
        #[unsafe(method_id(accessibilityChildren))]
        fn accessibility_children(&self) -> Option<Retained<objc2_foundation::NSArray>> {
            accessibility::children(self).unwrap_or_else(|| unsafe { msg_send![super(self), accessibilityChildren] })
        }
        #[unsafe(method(isAccessibilitySelectorAllowed:))]
        fn accessibility_selector_allowed(&self, selector: objc2::runtime::Sel) -> bool {
            accessibility::selector_allowed(self, selector)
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
    fn set_visual_transform(&self, transform: objc2_quartz_core::CATransform3D) {
        self.ivars().transform.set(Some(transform));
        self.restore_transform();
        // AppKit may recreate/reset a backing layer after the command batch.
        // Reapply our visual transform in its layer update lifecycle as well.
        self.setNeedsDisplay(true);
    }

    fn restore_transform(&self) {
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

    fn make(mtm: MainThreadMarker) -> Retained<NSView> {
        let view: Retained<Self> = unsafe {
            msg_send![super(Self::alloc(mtm).set_ivars(FlippedViewState {
                hit_test: Rc::new(Cell::new(false)),
                transform: Cell::new(None),
            })), initWithFrame: CGRect::ZERO]
        };
        Retained::into_super(view)
    }
}
define_class!(
    #[unsafe(super(objc2_app_kit::NSButtonCell))]
    #[thread_kind=MainThreadOnly]
    #[name="DotNativeMacButtonCell"]
    #[ivars=ButtonCellState]
    struct NativeButtonCell;
    impl NativeButtonCell {
        #[unsafe(method(drawImage:withFrame:inView:))]
        fn draw_image(&self, image: &NSImage, frame: CGRect, view: &NSView) {
            unsafe { let _: () = msg_send![super(self), drawImage: image, withFrame: frame, inView: view]; }
            // AppKit's unselected radio fill can be almost indistinguishable
            // from a plain surface. Keep its native glyph and add a clear rim.
            if self.state() == 0 && view.downcast_ref::<NativeRadio>().is_some() {
                let diameter = frame.size.width.min(frame.size.height) - 2.;
                if diameter > 0. {
                    let ring = objc2_app_kit::NSBezierPath::bezierPathWithOvalInRect(CGRect::new(
                        CGPoint::new(
                            frame.origin.x + (frame.size.width - diameter) / 2.,
                            frame.origin.y + (frame.size.height - diameter) / 2.,
                        ),
                        CGSize::new(diameter, diameter),
                    ));
                    NSColor::labelColor()
                        .colorWithAlphaComponent(if self.isEnabled() { 0.6 } else { 0.25 })
                        .setStroke();
                    ring.setLineWidth(1.);
                    ring.stroke();
                }
            }
        }
        #[unsafe(method(setHighlighted:))]
        fn set_highlighted(&self,value:bool) {
            unsafe{let _:()=msg_send![super(self),setHighlighted:value];}
            self.set_pressed(value);
        }
    }
);
struct ButtonCellState {
    id: u32,
    /// Last reported press state; keeps press/release events balanced even when
    /// AppKit clears highlighting without calling setHighlighted:.
    pressed: Cell<bool>,
}
impl NativeButtonCell {
    fn make(id: u32, mtm: MainThreadMarker) -> Retained<Self> {
        let allocated = Self::alloc(mtm).set_ivars(ButtonCellState {
            id,
            pressed: Cell::new(false),
        });
        unsafe { msg_send![super(allocated), initTextCell: &*NSString::from_str("")] }
    }
    fn set_pressed(&self, value: bool) {
        if self.ivars().pressed.replace(value) != value {
            crate::events::emit(
                self.ivars().id,
                7,
                if value { 1. } else { 0. },
                String::new(),
            );
        }
    }
}
/// NSButton runs a modal tracking loop inside mouseDown and returns after mouse-up.
/// Release any press still reported and resync hover the loop swallowed.
fn finish_button_tracking(button: &NSButton, state: &MacInteractionState) {
    if let Some(cell) = button
        .cell()
        .and_then(|cell| cell.downcast::<NativeButtonCell>().ok())
    {
        cell.set_pressed(false);
    }
    reconcile_hover(button, state);
}
fn update_tracking_area(view: &NSView, state: &MacInteractionState) {
    if let Some(old) = state.tracking.borrow_mut().take() {
        view.removeTrackingArea(&old);
    }
    use objc2_app_kit::{NSTrackingArea, NSTrackingAreaOptions as O};
    // A tracking area added while the cursor is already inside never reports
    // mouseExited unless it assumes inside. Re-rendering after a click recreates
    // areas under the cursor, which used to leave hover stuck on.
    let inside = reconcile_hover(view, state);
    let mut options = O::MouseEnteredAndExited | O::ActiveInKeyWindow | O::InVisibleRect;
    if inside {
        options |= O::AssumeInside;
    }
    let area = unsafe {
        NSTrackingArea::initWithRect_options_owner_userInfo(
            NSTrackingArea::alloc(),
            CGRect::ZERO,
            options,
            Some(view),
            None,
        )
    };
    view.addTrackingArea(&area);
    *state.tracking.borrow_mut() = Some(area);
}
fn set_hovered(state: &MacInteractionState, value: bool) {
    if state.hovered.replace(value) != value {
        crate::events::emit(state.id, 8, if value { 1. } else { 0. }, String::new());
    }
}
/// Sync the reported hover state with the real cursor position; returns it.
fn reconcile_hover(view: &NSView, state: &MacInteractionState) -> bool {
    let inside = view.window().is_some_and(|window| {
        if !window.isKeyWindow() || view.isHiddenOrHasHiddenAncestor() {
            return false;
        }
        let point = view.convertPoint_fromView(window.mouseLocationOutsideOfEventStream(), None);
        let visible = view.visibleRect();
        point.x >= visible.origin.x
            && point.y >= visible.origin.y
            && point.x < visible.origin.x + visible.size.width
            && point.y < visible.origin.y + visible.size.height
    });
    set_hovered(state, inside);
    inside
}
struct MacInteractionState {
    id: u32,
    tracking: RefCell<Option<Retained<objc2_app_kit::NSTrackingArea>>>,
    hovered: std::cell::Cell<bool>,
}
define_class!(
    #[unsafe(super(NSButton))]
    #[thread_kind = MainThreadOnly]
    #[name = "DotNativeMacButton"]
    #[ivars = MacInteractionState]
    struct NativeButton;
    impl NativeButton {
        #[unsafe(method(becomeFirstResponder))]
        fn become_first_responder(&self) -> bool { let ok:bool=unsafe{msg_send![super(self),becomeFirstResponder]}; if ok {crate::events::emit(self.ivars().id,4,1.,String::new());} ok }
        #[unsafe(method(resignFirstResponder))]
        fn resign_first_responder(&self) -> bool { let ok:bool=unsafe{msg_send![super(self),resignFirstResponder]}; if ok {crate::events::emit(self.ivars().id,4,0.,String::new());} ok }
        #[unsafe(method(mouseEntered:))]
        fn entered(&self, _event:&objc2_app_kit::NSEvent) {set_hovered(self.ivars(),true);}
        #[unsafe(method(mouseExited:))]
        fn exited(&self, _event:&objc2_app_kit::NSEvent) {set_hovered(self.ivars(),false);}
        #[unsafe(method(mouseDown:))]
        fn mouse_down(&self, event: &objc2_app_kit::NSEvent) {
            // AppKit does not always route the final un-highlight through
            // setHighlighted:, so release the pressed state here explicitly.
            unsafe { let _: () = msg_send![super(self), mouseDown: event]; }
            finish_button_tracking(self, self.ivars());
        }
        #[unsafe(method(updateTrackingAreas))]
        fn update_tracking(&self) {
            unsafe { let _:()=msg_send![super(self),updateTrackingAreas]; }
            update_tracking_area(self, self.ivars());
        }

        #[unsafe(method(dotnativeClick:))]
        fn click(&self, _sender: &NSButton) {
            crate::events::enqueue(self.ivars().id);
            // The button's modal mouse-tracking loop swallows mouseExited.
            reconcile_hover(self, self.ivars());
        }
    }
);
impl NativeButton {
    fn make(id: u32, mtm: MainThreadMarker) -> Retained<NSButton> {
        let allocated = Self::alloc(mtm).set_ivars(MacInteractionState {
            id,
            tracking: RefCell::new(None),
            hovered: std::cell::Cell::new(false),
        });
        // The unretained target is the control itself; no external target lifetime.
        let button: Retained<Self> =
            unsafe { msg_send![super(allocated), initWithFrame: CGRect::ZERO] };
        button.setCell(Some(&NativeButtonCell::make(id, mtm)));
        unsafe {
            button.setTarget(Some(&button));
            button.setAction(Some(sel!(dotnativeClick:)));
        }
        Retained::into_super(button)
    }
}
fn attributed_text(node: &Node) -> Retained<objc2_foundation::NSMutableAttributedString> {
    use objc2::AnyThread;
    use objc2_app_kit::{
        NSFontAttributeName, NSForegroundColorAttributeName, NSKernAttributeName,
        NSMutableParagraphStyle, NSParagraphStyleAttributeName, NSStrikethroughStyleAttributeName,
        NSUnderlineStyleAttributeName,
    };
    use objc2_foundation::{NSMutableAttributedString, NSNumber, NSRange};
    let text = NSString::from_str(&node.text);
    let result =
        NSMutableAttributedString::initWithString(NSMutableAttributedString::alloc(), &text);
    let range = NSRange::new(0, text.length());
    let paragraph = NSMutableParagraphStyle::new();
    paragraph.setAlignment(text_alignment(node));
    paragraph.setLineBreakMode(line_break(node));
    paragraph.setMinimumLineHeight(node.typography.line_height as _);
    paragraph.setMaximumLineHeight(node.typography.line_height as _);
    // Native attribute keys require these exact value classes and a UTF-16 range.
    unsafe {
        result.addAttribute_value_range(NSFontAttributeName, &styled_font(node), range);
        result.addAttribute_value_range(
            NSForegroundColorAttributeName,
            &color(node.style.foreground),
            range,
        );
        result.addAttribute_value_range(
            NSKernAttributeName,
            &NSNumber::new_f32(node.typography.letter_spacing),
            range,
        );
        result.addAttribute_value_range(NSParagraphStyleAttributeName, &paragraph, range);
        result.addAttribute_value_range(
            NSUnderlineStyleAttributeName,
            &NSNumber::new_i32((node.typography.decoration & 1 != 0) as i32),
            range,
        );
        result.addAttribute_value_range(
            NSStrikethroughStyleAttributeName,
            &NSNumber::new_i32((node.typography.decoration & 2 != 0) as i32),
            range,
        );
    }
    let mut offset = 0;
    for run in node.text_runs.iter() {
        let styled = node.run_style(run);
        let length = run.text.encode_utf16().count();
        let range = NSRange::new(offset, length);
        offset += length;
        unsafe {
            result.addAttribute_value_range(NSFontAttributeName, &styled_font(&styled), range);
            result.addAttribute_value_range(
                NSForegroundColorAttributeName,
                &color(styled.style.foreground),
                range,
            );
            result.addAttribute_value_range(
                NSUnderlineStyleAttributeName,
                &NSNumber::new_i32((styled.typography.decoration & 1 != 0) as i32),
                range,
            );
            result.addAttribute_value_range(
                NSStrikethroughStyleAttributeName,
                &NSNumber::new_i32((styled.typography.decoration & 2 != 0) as i32),
                range,
            );
        }
    }
    result
}

fn styled_font(node: &Node) -> Retained<NSFont> {
    let weight = [-0.8, -0.6, -0.4, 0., 0.23, 0.3, 0.4, 0.56, 0.62]
        [(node.typography.weight / 100 - 1) as usize];
    let size = node.style.font_size as _;
    let base = NSFont::systemFontOfSize_weight(size, weight);
    // Same PostScript lookup as iOS: the Windows family name is not the AppKit family.
    let mut descriptor = if let Some(face) = node
        .font_asset
        .as_ref()
        .and_then(|asset| NSFont::fontWithName_size(&NSString::from_str(&asset.face), size))
    {
        face.fontDescriptor()
    } else {
        let mut descriptor = base.fontDescriptor();
        if !node.typography.family.is_empty() {
            // A system descriptor retains a concrete font name; changing only its
            // family can still resolve to the system font. Start with family + traits.
            let family = NSString::from_str(&node.typography.family);
            descriptor = unsafe {
                let weight = objc2_foundation::NSNumber::new_f64(weight);
                let traits = objc2_foundation::NSDictionary::from_slices(
                    &[objc2_app_kit::NSFontWeightTrait],
                    &[&*weight as &objc2::runtime::AnyObject],
                );
                let keys = [
                    objc2_app_kit::NSFontFamilyAttribute,
                    objc2_app_kit::NSFontTraitsAttribute,
                ];
                let values: [&objc2::runtime::AnyObject; 2] = [&*family, &*traits];
                objc2_app_kit::NSFontDescriptor::fontDescriptorWithFontAttributes(Some(
                    &objc2_foundation::NSDictionary::from_slices(&keys, &values),
                ))
            };
        }
        descriptor
    };
    if node.typography.italic {
        let traits = descriptor.symbolicTraits()
            | objc2_app_kit::NSFontDescriptorSymbolicTraits::TraitItalic;
        descriptor = descriptor.fontDescriptorWithSymbolicTraits(traits);
    }
    if !node.font_axes.is_empty() {
        descriptor = unsafe {
            descriptor
                .fontDescriptorByAddingAttributes(&super::apple_fonts::variation_attributes(node))
        };
    }
    NSFont::fontWithDescriptor_size(&descriptor, size).unwrap_or(base)
}
fn line_break(node: &Node) -> NSLineBreakMode {
    match node.typography.overflow {
        1 => NSLineBreakMode::ByWordWrapping,
        2 => NSLineBreakMode::ByClipping,
        3 => NSLineBreakMode::ByTruncatingHead,
        4 => NSLineBreakMode::ByTruncatingMiddle,
        5 => NSLineBreakMode::ByTruncatingTail,
        _ if node.kind == Kind::Text => NSLineBreakMode::ByWordWrapping,
        _ => NSLineBreakMode::ByTruncatingTail,
    }
}
fn text_alignment(node: &Node) -> objc2_app_kit::NSTextAlignment {
    use objc2_app_kit::NSTextAlignment;
    match node.text_alignment() {
        1 => NSTextAlignment::Center,
        2 => NSTextAlignment::Right,
        3 => NSTextAlignment::Justified,
        _ => NSTextAlignment::Left,
    }
}
fn max_lines(node: &Node) -> isize {
    if node.typography.max_lines >= 0 {
        node.typography.max_lines as isize
    } else if node.kind == Kind::Text {
        0
    } else {
        1
    }
}

fn apply_gradient(parent: &objc2_quartz_core::CALayer, node: &Node) {
    use objc2_foundation::{NSArray, NSNumber};
    use objc2_quartz_core::{
        kCAGradientLayerAxial, kCAGradientLayerConic, kCAGradientLayerRadial, CAGradientLayer,
    };
    // CALayer hierarchy is confined to the UI thread; these are framework-owned decoration layers.
    let existing = unsafe { parent.sublayers() }.and_then(|layers| {
        layers.iter().find(|l| {
            l.name()
                .is_some_and(|name| name.to_string() == "DotNativeGradient")
        })
    });
    let Some(g) = &node.gradient else {
        if let Some(layer) = existing {
            layer.removeFromSuperlayer();
        }
        return;
    };
    let layer = existing
        .and_then(|layer| layer.downcast::<CAGradientLayer>().ok())
        .unwrap_or_else(|| {
            let layer = CAGradientLayer::new();
            layer.setName(Some(&NSString::from_str("DotNativeGradient")));
            parent.insertSublayer_atIndex(&layer, 0);
            layer
        });
    let bounds = parent.bounds();
    layer.setFrame(bounds);
    layer.setCornerRadius(node.style.radius as _);
    layer.setMasksToBounds(true);
    super::apple_box::clip(&layer, node, true);
    let colors: Vec<_> = g.stops.iter().map(|(_, c)| color(*c).CGColor()).collect();
    let objects: Vec<&objc2::runtime::AnyObject> = colors
        .iter()
        .map(|c| unsafe { &*((&**c as *const _) as *const objc2::runtime::AnyObject) })
        .collect();
    let locations: Vec<_> = g
        .stops
        .iter()
        .map(|(offset, _)| NSNumber::new_f32(*offset))
        .collect();
    unsafe {
        layer.setColors(Some(&NSArray::from_slice(&objects)));
    }
    layer.setLocations(Some(&NSArray::from_retained_slice(&locations)));
    layer.setStartPoint(CGPoint::new(g.start[0] as _, g.start[1] as _));
    let end = if g.kind == 2 {
        let radius = bounds.size.width.min(bounds.size.height) * g.end[0] as f64;
        CGPoint::new(
            g.start[0] as f64 + radius / bounds.size.width.max(1.),
            g.start[1] as f64 + radius / bounds.size.height.max(1.),
        )
    } else if g.kind == 3 {
        CGPoint::new(g.start[0] as f64, g.start[1] as f64 - 1.)
    } else {
        CGPoint::new(g.end[0] as _, g.end[1] as _)
    };
    layer.setEndPoint(end);
    unsafe {
        layer.setType(match g.kind {
            2 => kCAGradientLayerRadial,
            3 => kCAGradientLayerConic,
            _ => kCAGradientLayerAxial,
        });
    }
}

fn apply_visual(
    layer: &objc2_quartz_core::CALayer,
    node: &Node,
) -> objc2_quartz_core::CATransform3D {
    let v = node.visual;
    layer.setOpacity(v.opacity);
    layer.setBorderWidth(v.border_width as _);
    layer.setBorderColor(Some(&color(v.border_color).CGColor()));
    layer.setShadowColor(Some(&color(v.shadow_color).CGColor()));
    // A layer with shadowOpacity > 0 gets an offscreen shadow pass every frame (no
    // shadowPath), even when the colour is transparent; most nodes have no shadow.
    layer.setShadowOpacity(if v.shadow_color[3] == 0 { 0. } else { 1. });
    layer.setShadowRadius(v.shadow_blur as _);
    layer.setShadowOffset(CGSize::new(v.shadow_x as _, v.shadow_y as _));
    layer.setMasksToBounds(v.clip && node.kind != Kind::NavigationPage);
    let transform = objc2_quartz_core::CATransform3D::new_translation(
        v.translate_x as _,
        v.translate_y as _,
        0.,
    )
    .rotate((v.rotation as f64).to_radians(), 0., 0., 1.)
    // RTL-mirrored icons flip about the box center like a negative X scale.
    .scale(
        if node.mirrored() {
            -v.scale_x
        } else {
            v.scale_x
        } as _,
        v.scale_y as _,
        1.,
    );
    let p = node.projection;
    let projection = objc2_quartz_core::CATransform3D {
        m11: p[0] as _,
        m12: p[1] as _,
        m13: p[2] as _,
        m14: p[3] as _,
        m21: p[4] as _,
        m22: p[5] as _,
        m23: p[6] as _,
        m24: p[7] as _,
        m31: p[8] as _,
        m32: p[9] as _,
        m33: p[10] as _,
        m34: p[11] as _,
        m41: p[12] as _,
        m42: p[13] as _,
        m43: p[14] as _,
        m44: p[15] as _,
    };
    // AppKit uses a top-left anchor for backing layers. The public transform
    // contract uses the box center; conjugate without changing AppKit's anchor.
    let bounds = layer.bounds();
    let anchor = layer.anchorPoint();
    let pivot_x = bounds.size.width * (0.5 - anchor.x);
    let pivot_y = bounds.size.height * (0.5 - anchor.y);
    centered_transform(transform.concat(projection), pivot_x, pivot_y)
}

fn centered_transform(
    transform: objc2_quartz_core::CATransform3D,
    x: f64,
    y: f64,
) -> objc2_quartz_core::CATransform3D {
    use objc2_quartz_core::CATransform3D;
    CATransform3D::new_translation(-x, -y, 0.)
        .concat(transform)
        .concat(CATransform3D::new_translation(x, y, 0.))
}

#[cfg(test)]
mod transform_tests {
    use super::centered_transform;
    use objc2_quartz_core::CATransform3D;

    fn project(m: CATransform3D, x: f64, y: f64) -> (f64, f64) {
        let w = x * m.m14 + y * m.m24 + m.m44;
        (
            (x * m.m11 + y * m.m21 + m.m41) / w,
            (x * m.m12 + y * m.m22 + m.m42) / w,
        )
    }

    #[test]
    fn backing_layer_projection_uses_the_box_center() {
        let mut projection = CATransform3D::new_scale(1., 0.85, 1.);
        projection.m24 = -0.0013;
        projection.m44 = 1.027;
        projection.m43 = -9.;
        let centered = centered_transform(projection, 43., 18.);
        for (x, y) in [(0., 0.), (43., 18.), (86., 36.), (23., 9.)] {
            let relative = project(projection, x - 43., y - 18.);
            let actual = project(centered, x, y);
            assert!((actual.0 - (relative.0 + 43.)).abs() < 1e-9);
            assert!((actual.1 - (relative.1 + 18.)).abs() < 1e-9);
        }
    }

    #[test]
    fn centering_preserves_translation_and_center_anchored_layers() {
        let translation = CATransform3D::new_translation(5., -8., 0.);
        assert_eq!(
            project(centered_transform(translation, 43., 18.), 43., 18.),
            (48., 10.)
        );
        assert_eq!(centered_transform(translation, 0., 0.), translation);
    }
}

fn color(v: [u8; 4]) -> Retained<NSColor> {
    NSColor::colorWithSRGBRed_green_blue_alpha(
        v[0] as f64 / 255.,
        v[1] as f64 / 255.,
        v[2] as f64 / 255.,
        v[3] as f64 / 255.,
    )
}
fn label(mtm: MainThreadMarker) -> Retained<NSTextField> {
    let label = NSTextField::labelWithString(&NSString::from_str(""), mtm);
    label.setMaximumNumberOfLines(0);
    label.setLineBreakMode(NSLineBreakMode::ByWordWrapping);
    label
}
fn configure_label(view: &NSTextField, n: &Node) {
    view.setStringValue(&NSString::from_str(&n.text));
    view.setAlignment(text_alignment(n));
    view.setMaximumNumberOfLines(max_lines(n));
    view.setLineBreakMode(line_break(n));
    view.setFont(Some(&styled_font(n)));
    view.setTextColor(Some(&color(n.style.foreground)));
    view.setAttributedStringValue(&attributed_text(n));
}
fn configure_button(view: &NSButton, n: &Node) {
    view.setAttributedTitle(&attributed_text(n));
    view.setAlignment(text_alignment(n));
    view.setLineBreakMode(line_break(n));
    view.setFont(Some(&styled_font(n)));
    view.setBordered(false);
    view.setContentTintColor(Some(&color(n.style.foreground)));
}
unsafe extern "C-unwind" fn compare_paint_order(
    a: std::ptr::NonNull<NSView>,
    b: std::ptr::NonNull<NSView>,
    context: *mut std::ffi::c_void,
) -> objc2_foundation::NSComparisonResult {
    let order = unsafe { &*context.cast::<HashMap<usize, usize>>() };
    match order
        .get(&(a.as_ptr() as usize))
        .unwrap_or(&0)
        .cmp(order.get(&(b.as_ptr() as usize)).unwrap_or(&0))
    {
        std::cmp::Ordering::Less => objc2_foundation::NSComparisonResult::Ascending,
        std::cmp::Ordering::Greater => objc2_foundation::NSComparisonResult::Descending,
        _ => objc2_foundation::NSComparisonResult::Same,
    }
}
struct Entry {
    cells: super::cell_pool::CellPool<Retained<NSView>>,
    sidebar: Option<sidebar::Sidebar>,
    background: Option<super::apple_background::Background>,
    view: Retained<NSView>,
    label: Option<Retained<NSTextField>>,
    button: Option<Retained<NSButton>>,
    extra: Option<Retained<NSView>>,
    document: Option<Retained<NSView>>,
    hosted_type: String,
    field_events: Option<Retained<FieldEvents>>,
    /// Multiline TextField editor; `extra` is then its enclosing NSScrollView.
    text_view: Option<Retained<NativeTextView>>,
}
impl Entry {
    fn new(id: u32, node: &Node, mtm: MainThreadMarker) -> Self {
        let kind = node.kind;
        let view = FlippedView::make(mtm);
        let sidebar = (kind == Kind::DesktopNavigation).then(|| sidebar::Sidebar::new(id, mtm));
        if let Some(sidebar) = &sidebar {
            view.addSubview(&sidebar.controller.view());
        }
        view.setWantsLayer(true);
        let label = (kind == Kind::Text).then(|| label(mtm));
        let button = (kind == Kind::Button).then(|| NativeButton::make(id, mtm));
        if let Some(v) = &label {
            view.addSubview(v);
        }
        if let Some(v) = &button {
            view.addSubview(v);
        }
        let extra = match kind {
            Kind::RadioButton => Some(Retained::into_super(Retained::into_super(
                NativeRadio::make(id, mtm),
            ))),
            Kind::TextField => None,
            Kind::BottomNavigationBar => Some(Retained::into_super(NativeSegments::make(id, mtm))),
            Kind::Switch => Some(Retained::into_super(Retained::into_super(
                NativeToggle::make(id, mtm),
            ))),
            Kind::Slider => Some(Retained::into_super(Retained::into_super(
                NativeRange::make(id, mtm),
            ))),
            Kind::Image | Kind::Icon => Some(Retained::into_super(Retained::into_super(
                NSImageView::initWithFrame(NSImageView::alloc(mtm), CGRect::ZERO),
            ))),
            Kind::ScrollView => Some(Retained::into_super(Retained::into_super(
                scroll::NativeScroll::new(id, mtm),
            ))),
            Kind::Picker | Kind::DatePicker | Kind::WebView => controls::make(id, kind, mtm),
            _ => None,
        };
        let document = if let Some(sidebar) = &sidebar {
            Some(sidebar.content.clone())
        } else if kind == Kind::ScrollView {
            let doc = FlippedView::make(mtm);
            let scroll = extra
                .as_ref()
                .unwrap()
                .downcast_ref::<NSScrollView>()
                .unwrap();
            scroll.setDocumentView(Some(&doc));
            scroll.setHasVerticalScroller(true);
            scroll.setDrawsBackground(false);
            Some(doc)
        } else {
            None
        };
        if let Some(v) = &extra {
            view.addSubview(v);
        }
        let mut entry = Self {
            field_events: None,
            text_view: None,
            cells: Default::default(),
            sidebar,
            background: None,
            view,
            label,
            button,
            extra,
            document,
            hosted_type: String::new(),
        };
        if kind == Kind::TextField {
            entry.install_text_input(id, node, mtm);
        }
        entry
    }

    /// (Re)create the native editor for a TextField: NSTextField for single-line
    /// input, NSTextView in an NSScrollView for multiline input.
    fn install_text_input(&mut self, id: u32, node: &Node, mtm: MainThreadMarker) {
        let frame = self.extra.as_ref().map(|old| old.frame());
        if let Some(old) = self.extra.take() {
            old.removeFromSuperview();
        }
        self.field_events = None;
        self.text_view = None;
        let extra = if node.text_input.multiline() {
            let (scroll, text) = multiline_input(id, mtm);
            self.text_view = Some(text);
            scroll
        } else {
            let field = NativeField::make(id, mtm);
            self.field_events = Some(FieldEvents::attach(id, &field, mtm));
            Retained::into_super(Retained::into_super(field))
        };
        if let Some(frame) = frame {
            extra.setFrame(frame);
        }
        self.view.addSubview(&extra);
        self.extra = Some(extra);
    }

    fn release_platform_view(&mut self, id: u32) {
        if self.hosted_type.is_empty() {
            return;
        }
        if let Some(child) = self.extra.take() {
            crate::platform_view::detach(id, &self.hosted_type, Retained::as_ptr(&child).cast());
            child.removeFromSuperview();
        }
        self.hosted_type.clear();
    }
}
struct NoAnimations;
impl NoAnimations {
    fn new() -> Self {
        objc2_quartz_core::CATransaction::begin();
        objc2_quartz_core::CATransaction::setDisableActions(true);
        Self
    }
}
impl Drop for NoAnimations {
    fn drop(&mut self) {
        objc2_quartz_core::CATransaction::commit();
    }
}
struct Registry {
    toolbar: Option<Retained<toolbar::NativeToolbar>>,
    navigation: HashMap<u32, navigation::State>,
    sheets: HashMap<u32, Retained<modal::SheetWindow>>,
    host: Retained<NSView>,
    entries: HashMap<u32, Entry>,
    applied: im::HashMap<u32, std::sync::Arc<Node>>,
    frames: HashMap<u32, crate::engine::Frame>,
    root: u32,
    mtm: MainThreadMarker,
}
impl Registry {
    fn sync(&mut self, engine: &Engine) -> Result<()> {
        let frames: Vec<_> = engine
            .nodes()
            .map(|(id, _)| engine.frame(id).map(|f| (id, f)))
            .collect::<Result<_>>()?;
        autoreleasepool(|_| {
            let _transaction = NoAnimations::new();
            if self.root != engine.root() {
                if let Some(e) = self.entries.get(&self.root) {
                    e.view.removeFromSuperview();
                }
            }
            for (old, new) in super::row_recycling::plan(&self.applied, engine) {
                if let Some(view) = self.entries.remove(&old) {
                    if !view.hosted_type.is_empty() {
                        if let Some(child) = &view.extra {
                            crate::platform_view::rebind(
                                old,
                                new,
                                &view.hosted_type,
                                Retained::as_ptr(child).cast(),
                            );
                        }
                    }
                    self.entries.insert(new, view);
                    crate::events::rebind(old, new);
                }
            }
            crate::events::retain_bindings(|id| engine.node(id).is_some());
            self.entries.retain(|id, e| {
                if engine.node(*id).is_some() {
                    true
                } else {
                    e.release_platform_view(*id);
                    controls::release(*id);
                    e.view.removeFromSuperview();
                    false
                }
            });
            for (id, n) in engine.nodes() {
                let e = self
                    .entries
                    .entry(id)
                    .or_insert_with(|| Entry::new(id, n, self.mtm));
                if n.kind == Kind::TextField && e.text_view.is_some() != n.text_input.multiline() {
                    // Only reachable through row recycling; the protocol forbids
                    // changing multiline mode on a live node.
                    e.install_text_input(id, n, self.mtm);
                    // Force a full style and frame pass for the new editor.
                    self.applied.remove(&id);
                    self.frames.remove(&id);
                }
                if n.kind == Kind::TextField
                    && e.text_view.is_none()
                    && self
                        .applied
                        .get(&id)
                        .is_some_and(|old| old.text_input.password())
                        != n.text_input.password()
                {
                    let old = e
                        .extra
                        .as_ref()
                        .unwrap()
                        .downcast_ref::<NSTextField>()
                        .unwrap();
                    let focused = old.currentEditor().is_some();
                    let frame = old.frame();
                    let window = old.window();
                    if focused {
                        if let Some(window) = &window {
                            window.makeFirstResponder(None);
                        }
                    }
                    let field = if n.text_input.password() {
                        Retained::into_super(objc2_app_kit::NSSecureTextField::initWithFrame(
                            objc2_app_kit::NSSecureTextField::alloc(self.mtm),
                            frame,
                        ))
                    } else {
                        NativeField::make(id, self.mtm)
                    };
                    field.setFrame(frame);
                    configure_field(&field, n, Some(id));
                    old.removeFromSuperview();
                    e.field_events = Some(FieldEvents::attach(id, &field, self.mtm));
                    e.view.addSubview(&field);
                    if focused {
                        if let Some(window) = &window {
                            window.makeFirstResponder(Some(&field));
                        }
                    }
                    e.extra = Some(Retained::into_super(Retained::into_super(field)));
                }
                if n.kind == Kind::PlatformView && e.hosted_type != n.platform_view.as_ref() {
                    e.release_platform_view(id);
                    e.hosted_type = n.platform_view.to_string();
                    if let Some(pointer) =
                        crate::platform_view::create(id, n.platform_view.as_ref())
                    {
                        // SAFETY: plugin contract: create returns a +1 retained NSView (dotnative_core.h); the NonNull proves it is non-null.
                        let Some(child) =
                            (unsafe { Retained::<NSView>::from_raw(pointer.as_ptr().cast()) })
                        else {
                            continue;
                        };
                        child.setAutoresizingMask(
                            objc2_app_kit::NSAutoresizingMaskOptions::ViewWidthSizable
                                | objc2_app_kit::NSAutoresizingMaskOptions::ViewHeightSizable,
                        );
                        e.view.addSubview(&child);
                        e.extra = Some(child);
                    }
                }
                if let Some(scroll) = e
                    .extra
                    .as_ref()
                    .and_then(|v| v.downcast_ref::<scroll::NativeScroll>())
                {
                    scroll.begin_update();
                }
                if self
                    .applied
                    .get(&id)
                    .is_none_or(|o| o.resolved_flow != n.resolved_flow)
                {
                    // Natural alignment, switches, sliders and text editing follow
                    // the node's resolved direction rather than the app default.
                    let direction: isize = if n.is_rtl() { 1 } else { 0 };
                    let views = [
                        Some(&*e.view),
                        e.label.as_deref().map(|v| &***v),
                        e.button.as_deref().map(|v| &***v),
                        e.extra.as_deref(),
                    ];
                    for view in views.into_iter().flatten() {
                        unsafe {
                            let _: () = msg_send![view, setUserInterfaceLayoutDirection: direction];
                        }
                    }
                }
                if self.applied.get(&id).is_none_or(|o| {
                    o.text != n.text
                        || o.style != n.style
                        || o.typography != n.typography
                        || o.resolved_flow != n.resolved_flow
                        || o.extended_layout != n.extended_layout
                        || o.padding() != n.padding()
                        || o.control != n.control
                        || o.image != n.image
                        || o.image_tint != n.image_tint
                        || o.widget != n.widget
                }) {
                    // Native controls inherit their appearance from the surface
                    // they are drawn on, which may differ from the window theme.
                    // Transparent wrappers keep inheriting their parent's choice.
                    let [r, g, b, alpha] = n.style.background;
                    let appearance = (alpha == 255)
                        .then(|| {
                            let light = 299 * r as u32 + 587 * g as u32 + 114 * b as u32 >= 128_000;
                            objc2_app_kit::NSAppearance::appearanceNamed(unsafe {
                                if light {
                                    objc2_app_kit::NSAppearanceNameAqua
                                } else {
                                    objc2_app_kit::NSAppearanceNameDarkAqua
                                }
                            })
                        })
                        .flatten();
                    if e.view.appearance().as_deref() != appearance.as_deref() {
                        e.view.setAppearance(appearance.as_deref());
                    }
                    if let Some(layer) = e.view.layer() {
                        layer.setBackgroundColor(Some(&color(n.style.background).CGColor()));
                        layer.setCornerRadius(n.style.radius as f64);
                        layer.setMasksToBounds(true);
                    }
                    if let Some(v) = &e.label {
                        configure_label(v, n);
                    }
                    if let Some(v) = &e.button {
                        configure_button(v, n);
                    }
                    if let Some(v) = &e.extra {
                        match n.kind {
                            Kind::RadioButton => {
                                configure_radio(v.downcast_ref::<NSButton>().unwrap(), n)
                            }
                            Kind::TextField => match &e.text_view {
                                Some(text) => text.configure(n),
                                None => configure_field(
                                    v.downcast_ref::<NSTextField>().unwrap(),
                                    n,
                                    Some(id),
                                ),
                            },
                            Kind::BottomNavigationBar => configure_segments(
                                v.downcast_ref::<objc2_app_kit::NSControl>().unwrap(),
                                n,
                            ),
                            Kind::Switch => v
                                .downcast_ref::<NSSwitch>()
                                .unwrap()
                                .setState(if n.control.value != 0. { 1 } else { 0 }),
                            Kind::Slider => {
                                let slider = v.downcast_ref::<NSSlider>().unwrap();
                                slider.setMinValue(n.control.minimum as f64);
                                slider.setMaxValue(n.control.maximum as f64);
                                slider.setDoubleValue(n.control.value as f64);
                            }
                            Kind::Image | Kind::Icon => {
                                let image = v.downcast_ref::<NSImageView>().unwrap();
                                // Measurement validates decodable images; a fixed-size node may skip
                                // measurement, so an undecodable payload renders empty instead of aborting.
                                image.setImage(decoded_image(n).ok().as_deref());
                                image.setContentTintColor(
                                    n.image_tint
                                        .or_else(|| {
                                            (n.kind == Kind::Icon).then_some(n.style.foreground)
                                        })
                                        .map(color)
                                        .as_deref(),
                                );
                                image.setImageScaling(if n.kind == Kind::Image {
                                    NSImageScaling::ScaleAxesIndependently
                                } else {
                                    NSImageScaling::ScaleProportionallyUpOrDown
                                });
                            }
                            Kind::Picker | Kind::DatePicker | Kind::WebView => {
                                controls::configure(v, id, n)
                            }
                            _ => (),
                        }
                    }
                }
            }
            let mut row_hosts = HashMap::new();
            for (_, list) in engine.nodes().filter(|(_, n)| n.virtual_list) {
                let document = list.children[0];
                let rows = &engine.node(document).unwrap().children;
                let views: Vec<_> = rows
                    .iter()
                    .map(|id| (*id, self.entries[id].view.clone()))
                    .collect();
                let entry = self.entries.get_mut(&document).unwrap();
                entry
                    .cells
                    .sync(
                        rows,
                        || Ok(FlippedView::make(self.mtm)),
                        |cell| {
                            for child in cell.subviews() {
                                child.removeFromSuperview();
                            }
                            cell.removeFromSuperview();
                        },
                    )
                    .expect("AppKit cell creation is infallible");
                for (id, view) in views {
                    let cell = entry.cells.get(id);
                    if unsafe { cell.superview() }.as_deref() != Some(&entry.view) {
                        entry.view.addSubview(cell);
                    }
                    if unsafe { view.superview() }.as_deref() != Some(cell) {
                        cell.addSubview(&view);
                    }
                    let f = engine.frame(id).expect("preflighted row frame");
                    cell.setFrame(CGRect::new(
                        CGPoint::new(f.x as f64, f.y as f64),
                        CGSize::new(f.width as f64, f.height as f64),
                    ));
                    row_hosts.insert(id, cell.clone());
                }
            }
            for (id, old) in &self.applied {
                if let Some(new) = engine.node(*id).filter(|n| n.children != old.children) {
                    // Children that stay keep their view mounted: removing a view
                    // from its window resigns a focused text field.
                    let stable = old
                        .children
                        .iter()
                        .filter(|c| new.children.contains(c))
                        .eq(new.children.iter().filter(|c| old.children.contains(c)));
                    for child in &old.children {
                        // Modal hosts live in their sheet window.
                        if engine
                            .node(*child)
                            .is_some_and(|n| n.kind == Kind::ModalHost)
                        {
                            continue;
                        }
                        if stable && new.children.contains(child) {
                            continue;
                        }
                        if let Some(e) = self
                            .entries
                            .get(child)
                            .filter(|_| !row_hosts.contains_key(child))
                        {
                            e.view.removeFromSuperview();
                        }
                    }
                }
            }
            for (id, n) in engine.nodes() {
                if self
                    .applied
                    .get(&id)
                    .is_none_or(|old| !std::ptr::eq(&**old, n) && (old.children != n.children))
                {
                    for child in &n.children {
                        if row_hosts.contains_key(child)
                            || engine
                                .node(*child)
                                .is_some_and(|c| c.kind == Kind::ModalHost)
                        {
                            continue;
                        }
                        let parent = self.entries[&id]
                            .document
                            .as_deref()
                            .unwrap_or(&self.entries[&id].view);
                        let view = &self.entries[child].view;
                        // SAFETY: plain property read on the main thread.
                        if unsafe { view.superview() }
                            .is_some_and(|superview| std::ptr::eq(&*superview, parent))
                        {
                            continue;
                        }
                        parent.addSubview(view);
                    }
                }
            }
            for (id, node) in engine.nodes() {
                if self.applied.get(&id).is_none_or(|old| {
                    !std::ptr::eq(&**old, node)
                        && ({
                            old.paint_children != node.paint_children
                                || old.children != node.children
                        })
                }) {
                    let mut order: HashMap<usize, usize> = node
                        .paint_children
                        .iter()
                        .enumerate()
                        .map(|(index, child)| {
                            (
                                Retained::as_ptr(
                                    row_hosts.get(child).unwrap_or(&self.entries[child].view),
                                ) as usize,
                                index + 1,
                            )
                        })
                        .collect();
                    let parent = self.entries[&id]
                        .document
                        .as_deref()
                        .unwrap_or(&self.entries[&id].view);
                    // AppKit invokes the comparator synchronously; the map and retained views live through this call.
                    unsafe {
                        parent.sortSubviewsUsingFunction_context(
                            compare_paint_order,
                            (&mut order as *mut HashMap<usize, usize>).cast(),
                        );
                    }
                }
            }
            if engine.root() != 0 && self.root != engine.root() {
                self.host.addSubview(&self.entries[&engine.root()].view);
            }
            self.frames.retain(|id, _| engine.node(*id).is_some());
            let mut moved = HashSet::new();
            let sidebar_children: HashSet<_> = engine
                .nodes()
                .filter(|(_, node)| node.kind == Kind::DesktopNavigation)
                .flat_map(|(_, node)| node.children.iter().copied())
                .collect();
            for (id, f) in frames {
                let e = &self.entries[&id];
                if let Some(sidebar) = &e.sidebar {
                    sidebar.sync(engine.node(id).unwrap(), f.width as f64, f.height as f64);
                }
                let p = engine.node(id).unwrap().padding().map(f64::from);
                let geometry_changed = self.frames.get(&id) != Some(&f);
                if geometry_changed {
                    moved.insert(id);
                }
                let padding_changed = self
                    .applied
                    .get(&id)
                    .is_none_or(|old| old.padding().map(f64::from) != p);
                if geometry_changed {
                    if let Some(layer) = e.view.layer() {
                        layer.setTransform(objc2_quartz_core::CATransform3D::new_scale(1., 1., 1.));
                    }
                    let in_sidebar = sidebar_children.contains(&id);
                    e.view.setFrame(CGRect::new(
                        CGPoint::new(
                            if in_sidebar || row_hosts.contains_key(&id) {
                                0.
                            } else {
                                f.x as f64
                            },
                            if row_hosts.contains_key(&id) {
                                0.
                            } else {
                                f.y as f64
                            },
                        ),
                        CGSize::new(f.width as f64, f.height as f64),
                    ));
                    self.frames.insert(id, f);
                }
                if geometry_changed
                    || padding_changed
                    || self.applied.get(&id).is_none_or(|old| {
                        old.image_fit != engine.node(id).unwrap().image_fit
                            || old.image != engine.node(id).unwrap().image
                    })
                {
                    let inner = CGRect::new(
                        CGPoint::new(p[0], p[1]),
                        CGSize::new(
                            (f.width as f64 - p[0] - p[2]).max(0.),
                            (f.height as f64 - p[1] - p[3]).max(0.),
                        ),
                    );
                    if let Some(v) = &e.label {
                        v.setFrame(inner);
                    }
                    if let Some(v) = &e.button {
                        v.setFrame(inner);
                    }
                    if let Some(v) = &e.extra {
                        v.setFrame(if engine.node(id).unwrap().kind == Kind::Image {
                            let size = v
                                .downcast_ref::<NSImageView>()
                                .unwrap()
                                .image()
                                .map_or(CGSize::ZERO, |image| image.size());
                            let r = crate::image_fit::rect(
                                engine.node(id).unwrap().image_fit,
                                [size.width as f32, size.height as f32],
                                [inner.size.width as f32, inner.size.height as f32],
                            );
                            CGRect::new(
                                CGPoint::new(
                                    inner.origin.x + r[0] as f64,
                                    inner.origin.y + r[1] as f64,
                                ),
                                CGSize::new(r[2] as f64, r[3] as f64),
                            )
                        } else if e.document.is_some() {
                            CGRect::new(CGPoint::ZERO, CGSize::new(f.width as f64, f.height as f64))
                        } else {
                            inner
                        });
                        if let Some(text) = &e.text_view {
                            fit_multiline(v, text);
                        }
                    }
                }
                if let Some(doc) = e.document.as_ref().filter(|_| e.sidebar.is_none()) {
                    let extent = engine
                        .node(id)
                        .unwrap()
                        .children
                        .iter()
                        .filter_map(|child| engine.frame(*child).ok())
                        .fold(CGSize::new(f.width as f64, 0.), |size, c| {
                            CGSize::new(
                                size.width.max((c.x + c.width) as f64),
                                size.height.max((c.y + c.height) as f64),
                            )
                        });
                    let horizontal = engine.node(id).unwrap().scroll_axis == 1;
                    let scroll = e
                        .extra
                        .as_ref()
                        .unwrap()
                        .downcast_ref::<NSScrollView>()
                        .unwrap();
                    if self
                        .applied
                        .get(&id)
                        .is_none_or(|old| old.scroll_axis != engine.node(id).unwrap().scroll_axis)
                    {
                        scroll.setHasHorizontalScroller(horizontal);
                        scroll.setHasVerticalScroller(!horizontal);
                    }
                    // Classic (non-overlay) scrollers consume viewport space.
                    let viewport = scroll.contentView().bounds().size;
                    let extent = if horizontal {
                        CGSize::new(extent.width.max(viewport.width), viewport.height)
                    } else {
                        CGSize::new(viewport.width, extent.height.max(viewport.height))
                    };
                    let document_frame = CGRect::new(CGPoint::ZERO, extent);
                    if doc.frame() != document_frame {
                        doc.setFrame(document_frame);
                    }
                    if self
                        .applied
                        .get(&id)
                        .is_some_and(|old| old.scroll_axis != engine.node(id).unwrap().scroll_axis)
                    {
                        doc.scrollPoint(CGPoint::ZERO);
                    }
                    scroll
                        .downcast_ref::<scroll::NativeScroll>()
                        .unwrap()
                        .configure(engine.node(id).unwrap(), !self.applied.contains_key(&id));
                }
                let n = engine.node(id).unwrap();
                if n.kind == Kind::TextField
                    && n.control.focus_revision > 0
                    && self.applied.get(&id).is_none_or(|old| {
                        !std::ptr::eq(&**old, n)
                            && (old.control.focus_revision != n.control.focus_revision)
                    })
                {
                    if let Some(window) = e.view.window() {
                        let target: Option<&objc2_app_kit::NSResponder> = match &e.text_view {
                            Some(text) => Some(text),
                            None => e.extra.as_deref().map(|v| &**v),
                        };
                        window.makeFirstResponder(if n.control.focus_requested {
                            target
                        } else {
                            None
                        });
                    }
                }
            }
            if let Some(window) = self.host.window() {
                // Window chrome (including the toolbar) lives outside the sidebar
                // view hierarchy and must follow the application's requested theme.
                let mode = engine.node(engine.root()).and_then(|root| match root.kind {
                    Kind::Navigation => Some(root.control.focus_revision),
                    Kind::DesktopNavigation => Some(root.desktop_navigation.theme),
                    _ => engine
                        .window_navigation()
                        .map(|navigation| navigation.control.focus_revision),
                });
                if let Some(mode) = mode {
                    let appearance = match mode {
                        1 => objc2_app_kit::NSAppearance::appearanceNamed(unsafe {
                            objc2_app_kit::NSAppearanceNameAqua
                        }),
                        2 => objc2_app_kit::NSAppearance::appearanceNamed(unsafe {
                            objc2_app_kit::NSAppearanceNameDarkAqua
                        }),
                        _ => None,
                    };
                    if window.appearance().as_deref() != appearance.as_deref() {
                        window.setAppearance(appearance.as_deref());
                    }
                }
                let header = engine.nodes().find(|(id, node)| {
                    node.kind == Kind::NavigationHeader
                        && navigation::active_descendant(engine, *id)
                });
                match header {
                    Some((id, node)) if node.header.visible => {
                        if self.toolbar.is_none()
                            || self.applied.get(&id).is_none_or(|old| {
                                !std::ptr::eq(&**old, node)
                                    && ({ old.text != node.text || old.header != node.header })
                            })
                        {
                            let bar = toolbar::NativeToolbar::make(id, node, self.mtm);
                            window.setTitle(&NSString::from_str(&node.text));
                            window.setToolbarStyle(objc2_app_kit::NSWindowToolbarStyle::Unified);
                            window.setToolbar(Some(&bar));
                            self.toolbar = Some(bar);
                        }
                    }
                    _ if self.toolbar.is_some() => {
                        window.setToolbar(None);
                        self.toolbar = None;
                    }
                    _ => (),
                }
            }
            self.root = engine.root();
            for (id, node) in engine.nodes() {
                if !super::apple_box::layer_needs_sync(
                    self.applied.get(&id).map(|old| &**old),
                    node,
                    moved.contains(&id),
                ) {
                    continue;
                }
                let entry = &self.entries[&id];
                if let Some(button) = &entry.button {
                    button.setEnabled(node.enabled);
                }
                if let Some(extra) = &entry.extra {
                    if let Some(control) = extra.downcast_ref::<objc2_app_kit::NSControl>() {
                        control.setEnabled(node.enabled);
                    }
                }
                if let Some(text) = &entry.text_view {
                    text.set_enabled(node.enabled);
                }
                // Navigation owns page visibility, including both pages while
                // animating. Reapplying hidden during a style update can cancel
                // AppKit's backing-layer animation on older macOS releases.
                if node.kind != Kind::NavigationPage {
                    self.entries[&id]
                        .view
                        .setHidden(node.behavior.visibility != 0);
                    // Keep AppKit's alpha in sync as well as the backing layer;
                    // newly mounted views initialize their layer from this value.
                    self.entries[&id]
                        .view
                        .setAlphaValue(node.visual.opacity as f64);
                }
            }
            // Complete AppKit view updates before applying layer transforms.
            // A parent's visibility/alpha update can reset its descendants' layers.
            for (id, node) in engine.nodes() {
                if !super::apple_box::layer_needs_sync(
                    self.applied.get(&id).map(|old| &**old),
                    node,
                    moved.contains(&id),
                ) {
                    continue;
                }
                if let Some(layer) = self.entries[&id].view.layer() {
                    if node.kind != Kind::NavigationPage {
                        let transform = apply_visual(&layer, node);
                        self.entries[&id]
                            .view
                            .downcast_ref::<FlippedView>()
                            .unwrap()
                            .set_visual_transform(transform);
                    }
                    apply_gradient(&layer, node);
                    super::apple_background::sync(
                        &layer,
                        node,
                        &mut self.entries.get_mut(&id).unwrap().background,
                        self.applied.get(&id).is_none_or(|old| {
                            !std::ptr::eq(&**old, node)
                                && (old.background_image != node.background_image)
                        }),
                    );
                    super::apple_box::apply(&layer, node);
                }
            }
            for (id, node) in engine.nodes() {
                gestures::sync(
                    id,
                    &self.entries[&id].view,
                    self.applied.get(&id).map(|old| &**old),
                    node,
                    self.mtm,
                );
            }
            self.applied = engine.presentation_nodes();
        });
        self.sync_navigation(engine);
        modal::sync(
            &mut self.sheets,
            engine,
            &self.entries,
            &self.host,
            self.mtm,
        );
        Ok(())
    }
}
/// Tells each plugin that its hosted view is going away. `Registry::drop` calls
/// this before the views are removed so plugins release per-node state.
fn detach_hosted<'a>(
    views: impl Iterator<Item = (u32, &'a str, *const std::ffi::c_void)>,
    mut detach: impl FnMut(u32, &str, *const std::ffi::c_void),
) {
    for (id, type_name, view) in views {
        detach(id, type_name, view);
    }
}
impl Drop for Registry {
    fn drop(&mut self) {
        for sheet in self.sheets.values() {
            if sheet.is_presented() {
                sheet.end(false);
            }
        }
        if self.toolbar.is_some() {
            if let Some(window) = self.host.window() {
                window.setToolbar(None);
            }
        }
        detach_hosted(
            self.entries.iter().filter_map(|(id, e)| {
                let view = e.extra.as_ref().filter(|_| !e.hosted_type.is_empty())?;
                Some((*id, e.hosted_type.as_str(), Retained::as_ptr(view).cast()))
            }),
            crate::platform_view::detach,
        );
        for e in self.entries.values() {
            e.view.removeFromSuperview();
        }
    }
}
struct NativeMeasurer {
    radio: Option<Retained<NSButton>>,
    field: Option<Retained<NSTextField>>,
    multiline: Option<Retained<NSTextField>>,
    segments: Option<Retained<objc2_app_kit::NSControl>>,
    toggle: Option<Retained<NSSwitch>>,
    slider: Option<Retained<NSSlider>>,
    label: Retained<NSTextField>,
    button: Retained<NSButton>,
}
impl Measure for NativeMeasurer {
    fn validate_style(&self, node: &Node) -> Result<()> {
        // Unsupported presentation features degrade; only real protocol or
        // asset errors (e.g. font registration) reject the transaction.
        if node.kind == Kind::BottomNavigationBar {
            sf_symbols::warn_once("macos:bottom-navigation", || {
                "BottomNavigationBar has no AppKit equivalent; rendering it as a segmented control"
                    .into()
            });
        }
        super::apple_fonts::register(node)
    }
    fn measure(
        &mut self,
        n: &Node,
        known: Size<Option<f32>>,
        available: Size<AvailableSpace>,
    ) -> Result<Size<f32>> {
        autoreleasepool(|_| {
            if let Some(size) = controls::measure(n, known, self.label.mtm()) {
                return Ok(size);
            }
            // The window owns the toolbar; its marker consumes no content space.
            if n.kind == Kind::PlatformView {
                return Ok(Size {
                    width: known.width.unwrap_or(0.),
                    height: known.height.unwrap_or(0.),
                });
            }
            if n.kind == Kind::NavigationHeader {
                return Ok(Size {
                    width: known.width.unwrap_or(0.),
                    height: 0.,
                });
            }
            if matches!(n.kind, Kind::Image | Kind::Icon) {
                let size = decoded_image(n)?.size();
                return Ok(Size {
                    width: known.width.unwrap_or(size.width as f32),
                    height: known.height.unwrap_or(size.height as f32),
                });
            }
            if n.kind == Kind::BottomNavigationBar {
                let view = self
                    .segments
                    .get_or_insert_with(|| NativeSegments::make(0, self.label.mtm()));
                configure_segments(view, n);
                let size = view.fittingSize();
                let width = match available.width {
                    AvailableSpace::Definite(v) => v.max(size.width as f32),
                    _ => size.width as f32,
                };
                return Ok(Size {
                    width: known.width.unwrap_or(width.ceil()),
                    height: known.height.unwrap_or((size.height as f32).ceil()),
                });
            }
            if n.kind == Kind::Switch {
                let view = self.toggle.get_or_insert_with(|| {
                    NSSwitch::initWithFrame(NSSwitch::alloc(self.label.mtm()), CGRect::ZERO)
                });
                let size = view.fittingSize();
                return Ok(Size {
                    width: known.width.unwrap_or((size.width as f32).ceil()),
                    height: known.height.unwrap_or((size.height as f32).ceil()),
                });
            }
            if n.kind == Kind::Slider {
                let view = self.slider.get_or_insert_with(|| {
                    NSSlider::initWithFrame(
                        NSSlider::alloc(self.label.mtm()),
                        CGRect::new(CGPoint::ZERO, CGSize::new(120., 0.)),
                    )
                });
                let size = view.fittingSize();
                return Ok(Size {
                    width: known.width.unwrap_or((size.width.max(120.) as f32).ceil()),
                    height: known.height.unwrap_or((size.height as f32).ceil()),
                });
            }
            let mut minimum = CGSize::ZERO;
            let cell = match n.kind {
                Kind::RadioButton => {
                    let radio = self
                        .radio
                        .get_or_insert_with(|| NativeRadio::make(0, self.label.mtm()));
                    configure_radio(radio, n);
                    radio.cell()
                }
                Kind::TextField if n.text_input.multiline() => {
                    // A wrapping NSTextField cell approximates NSTextView metrics
                    // (zero inset, zero line-fragment padding) without a text system.
                    let field = self.multiline.get_or_insert_with(|| {
                        NSTextField::initWithFrame(
                            NSTextField::alloc(self.label.mtm()),
                            CGRect::ZERO,
                        )
                    });
                    let mut measured = n.clone();
                    if measured.text.is_empty() {
                        measured.text = n.control.placeholder.clone();
                    }
                    configure_field(field, &measured, None);
                    field.setUsesSingleLineMode(false);
                    field.setMaximumNumberOfLines(n.typography.max_lines.max(0) as isize);
                    field.setLineBreakMode(NSLineBreakMode::ByWordWrapping);
                    let cell = field.cell();
                    if let Some(cell) = &cell {
                        cell.setWraps(true);
                        cell.setScrollable(false);
                    }
                    minimum = CGSize::new(120., 64.);
                    cell
                }
                Kind::TextField => {
                    let field = self.field.get_or_insert_with(|| {
                        NSTextField::initWithFrame(
                            NSTextField::alloc(self.label.mtm()),
                            CGRect::ZERO,
                        )
                    });
                    configure_field(field, n, None);
                    field.cell()
                }
                Kind::Text => {
                    configure_label(&self.label, n);
                    self.label.cell()
                }
                Kind::Button => {
                    configure_button(&self.button, n);
                    self.button.cell()
                }
                _ => return Err(Error::Measurement("container measure")),
            }
            .ok_or(Error::Measurement("missing AppKit cell"))?;
            let width = known.width.map(f64::from).unwrap_or(match available.width {
                AvailableSpace::Definite(v) => v.max(0.) as f64,
                AvailableSpace::MinContent => 0.,
                AvailableSpace::MaxContent => 1e9,
            });
            let size = cell.cellSizeForBounds(CGRect::new(CGPoint::ZERO, CGSize::new(width, 1e9)));
            // AppKit returns fractional points; rounding down through f32 can
            // truncate the last glyph or line, so measured text is ceiled.
            Ok(Size {
                width: known
                    .width
                    .unwrap_or((size.width.max(minimum.width) as f32).ceil()),
                height: known
                    .height
                    .unwrap_or((size.height.max(minimum.height) as f32).ceil()),
            })
        })
    }
}
thread_local! {static REGISTRY:RefCell<Option<Registry>>=const {RefCell::new(None)};}
/// # Safety
/// Host is a live main-thread NSView, retained here for the session lifetime.
#[no_mangle]
pub unsafe extern "C" fn dotnative_macos_initialize(host: *mut NSView) -> i32 {
    let Some(mtm) = MainThreadMarker::new() else {
        return -1;
    };
    let Some(host) = (unsafe { Retained::retain(host) }) else {
        return -1;
    };
    if crate::initialize(Box::new(NativeMeasurer {
        radio: None,
        field: None,
        multiline: None,
        segments: None,
        toggle: None,
        slider: None,
        label: label(mtm),
        button: NSButton::initWithFrame(NSButton::alloc(mtm), CGRect::ZERO),
    }))
    .is_err()
    {
        return -1;
    }
    let status = REGISTRY.with(|r| {
        let Ok(mut r) = r.try_borrow_mut() else {
            return -1;
        };
        *r = Some(Registry {
            toolbar: None,
            navigation: HashMap::new(),
            sheets: HashMap::new(),
            host,
            entries: HashMap::new(),
            applied: im::HashMap::new(),
            frames: HashMap::new(),
            root: 0,
            mtm,
        });
        0
    });
    if status != 0 {
        return status;
    }
    super::apple_locale::observe(mtm);
    0
}
pub(crate) fn flush(bytes: &[u8]) -> Result<()> {
    REGISTRY.with(|r| {
        let mut r = r
            .try_borrow_mut()
            .map_err(|_| Error::Tree("reentrant AppKit sync"))?;
        let r = r
            .as_mut()
            .ok_or(Error::Tree("initialize AppKit before flush"))?;
        crate::ENGINE.with(|e| {
            let mut e = e
                .try_borrow_mut()
                .map_err(|_| Error::Tree("reentrant engine"))?;
            let e = e.as_mut().ok_or(Error::Tree("missing engine"))?;
            e.flush(bytes)?;
            e.report_layouts()?;
            let plan = accessibility::plan(r, e);
            r.sync(e)?;
            accessibility::apply(r, e, plan);
            controls::perform(e.take_actions(), &r.host);
            Ok(())
        })
    })
}

#[cfg(test)]
mod font_tests {
    fn font_fixture(name: &str, embedded: &[u8]) -> Vec<u8> {
        if let Some(directory) = std::env::var_os("DOTNATIVE_FONT_COLLECTION_FIXTURES") {
            std::fs::read(std::path::Path::new(&directory).join(name)).unwrap()
        } else {
            embedded.to_vec()
        }
    }
    #[test]
    fn asset_family_and_variation_change_native_glyph_metrics() {
        let mut engine = crate::tests::engine();
        engine.flush(&crate::tests::initial()).unwrap();
        let mut node = engine.node(2).unwrap().clone();
        node.typography.family = std::sync::Arc::from("DotNativeTest");
        node.font_asset = Some(
            crate::font_assets::FontAsset::new(
                "DotNativeTest",
                &font_fixture(
                    "DotNativeTest.ttf",
                    include_bytes!("../../tests/fixtures/DotNativeTest.ttf"),
                ),
            )
            .unwrap(),
        );
        super::super::apple_fonts::register(&node).unwrap();
        let regular_asset = node.font_asset.clone();
        let font = super::styled_font(&node);
        assert_eq!(font.familyName().unwrap().to_string(), "DotNativeTest");
        let narrow = font.advancementForGlyph(2).width;
        node.font_axes = std::sync::Arc::from([(*b"wdth", 200.)]);
        let wide = super::styled_font(&node).advancementForGlyph(2).width;
        assert!(
            wide > narrow * 1.5,
            "native variation metrics: {narrow} -> {wide}"
        );
        node.font_axes = std::sync::Arc::from([]);
        assert_eq!(
            super::styled_font(&node).advancementForGlyph(2).width,
            narrow
        );
        node.font_asset = Some(
            crate::font_assets::FontAsset::new(
                "DotNativeTest",
                &font_fixture(
                    "DotNativeTest-Bold.ttf",
                    include_bytes!("../../tests/fixtures/DotNativeTest-Bold.ttf"),
                ),
            )
            .unwrap(),
        );
        super::super::apple_fonts::register(&node).unwrap();
        node.typography.weight = 700;
        let bold = super::styled_font(&node);
        assert_eq!(bold.familyName().unwrap().to_string(), "DotNativeTest");
        assert!(bold.advancementForGlyph(2).width > narrow * 1.4);
        node.typography.weight = 400;
        // An explicitly selected Bold asset stays Bold even with the default
        // weight. Restore the regular asset to test switching back to that face.
        assert_eq!(
            super::styled_font(&node).fontName().to_string(),
            bold.fontName().to_string()
        );
        node.font_asset = regular_asset;
        assert_eq!(
            super::styled_font(&node).advancementForGlyph(2).width,
            narrow
        );
        if let Some(directory) = std::env::var_os("DOTNATIVE_FONT_COLLECTION_FIXTURES") {
            let cff =
                std::fs::read(std::path::Path::new(&directory).join("DotNativeCff.otf")).unwrap();
            node.typography.family = "DotNativeCff".into();
            node.font_asset =
                Some(crate::font_assets::FontAsset::new("DotNativeCff", &cff).unwrap());
            super::super::apple_fonts::register(&node).unwrap();
            let font = super::styled_font(&node);
            assert_eq!(font.familyName().unwrap().to_string(), "DotNativeCff");
            assert!(
                (font.advancementForGlyph(1).width - node.style.font_size as f64 * 0.6).abs()
                    < 0.01
            );
        }
    }
}

#[cfg(test)]
mod detach_tests {
    // Registering a factory (`dotnative_register_platform_view`) and building a
    // `Registry` both require the OS main thread, which cargo's test threads are
    // not, so this exercises the helper `Registry::drop` uses, with a counting
    // callback in place of `platform_view::detach`.
    #[test]
    fn detach_hosted_calls_back_once_per_view() {
        let (a, b) = (1u8, 2u8);
        let mut seen = Vec::new();
        super::detach_hosted(
            [
                (7, "one", std::ptr::from_ref(&a).cast()),
                (9, "two", std::ptr::from_ref(&b).cast()),
            ]
            .into_iter(),
            |id, name, view| seen.push((id, name.to_string(), view as usize)),
        );
        assert_eq!(
            seen,
            [
                (7, "one".to_string(), std::ptr::from_ref(&a) as usize),
                (9, "two".to_string(), std::ptr::from_ref(&b) as usize)
            ]
        );
    }
}
