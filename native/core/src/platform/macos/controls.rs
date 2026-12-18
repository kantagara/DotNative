//! AppKit Picker (NSPopUpButton), DatePicker (NSDatePicker), WebView (WKWebView)
//! and NSAlert sheets. Protocol state comes from `crate::native_controls`.
use crate::native_controls::{self as nc, Action, DateSpec, Dialog};
use crate::{Kind, Node, Size};
use block2::RcBlock;
use objc2::{
    define_class, msg_send,
    rc::Retained,
    runtime::{AnyClass, AnyObject, ProtocolObject},
    sel, DefinedClass, MainThreadMarker, MainThreadOnly,
};
use objc2_app_kit::{NSButton, NSControl, NSResponder, NSTextField, NSView};
use objc2_core_foundation::{CGPoint, CGRect, CGSize};
use objc2_foundation::{NSError, NSObject, NSObjectProtocol, NSString, NSURLRequest, NSURL};
mod date;
mod dialog;
mod picker;
mod web;
use objc2_web_kit::{
    WKNavigation, WKNavigationAction, WKNavigationActionPolicy, WKNavigationDelegate,
    WKScriptMessage, WKScriptMessageHandler, WKUserContentController, WKUserScript,
    WKUserScriptInjectionTime, WKWebView, WKWebViewConfiguration,
};
use std::{
    cell::{Cell, RefCell},
    collections::HashMap,
    ffi::c_void,
};

use date::*;
pub(super) use dialog::perform;
use picker::*;
use web::*;

thread_local! {
    static MEASURE: RefCell<Option<(Retained<NativePicker>, Retained<NativeDate>)>> = const { RefCell::new(None) };
}
/// Creates the AppKit view for a node of kind 18–20.
pub(super) fn make(id: u32, kind: Kind, mtm: MainThreadMarker) -> Option<Retained<NSView>> {
    match kind {
        Kind::Picker => Some(Retained::into_super(Retained::into_super(
            Retained::into_super(Retained::into_super(NativePicker::make(id, mtm))),
        ))),
        Kind::DatePicker => Some(Retained::into_super(Retained::into_super(
            Retained::into_super(NativeDate::make(id, mtm)),
        ))),
        Kind::WebView => Some(make_web(id, mtm)),
        _ => None,
    }
}

/// Forgets per-node state when a node's view is removed.
pub(super) fn release(id: u32) {
    if let Some(state) = WEBS.with(|w| w.borrow_mut().remove(&id)) {
        detach(state);
    }
    nc::unregister_web(id);
}

/// Applies retained node state to a view created by [`make`].
pub(super) fn configure(view: &NSView, id: u32, node: &Node) {
    match node.kind {
        Kind::Picker => {
            if let Some(picker) = view.downcast_ref::<NativePicker>() {
                configure_picker(picker, node, Some(picker.ivars()));
            }
        }
        Kind::DatePicker => {
            if let Some(picker) = view.downcast_ref::<NativeDate>() {
                let spec = node.widget.date();
                picker.ivars().spec.set(spec);
                configure_date(picker, spec);
            }
        }
        Kind::WebView => configure_web(id, node),
        _ => (),
    }
}

/// Intrinsic size for kinds 18–20; `None` for other kinds.
pub(super) fn measure(
    node: &Node,
    known: Size<Option<f32>>,
    mtm: MainThreadMarker,
) -> Option<Size<f32>> {
    let size = match node.kind {
        Kind::WebView => CGSize::ZERO,
        Kind::Picker | Kind::DatePicker => MEASURE.with(|m| {
            let mut m = m.borrow_mut();
            let (picker, date) =
                m.get_or_insert_with(|| (NativePicker::make(0, mtm), NativeDate::make(0, mtm)));
            if node.kind == Kind::Picker {
                configure_picker(picker, node, None);
                let size = picker.fittingSize();
                CGSize::new(size.width.max(80.), size.height)
            } else {
                configure_date(date, node.widget.date());
                date.setFrame(CGRect::new(CGPoint::ZERO, CGSize::ZERO));
                date.sizeToFit();
                date.frame().size
            }
        }),
        _ => return None,
    };
    Some(Size {
        width: known.width.unwrap_or((size.width as f32).ceil()),
        height: known.height.unwrap_or((size.height as f32).ceil()),
    })
}
