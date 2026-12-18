//! UIKit Picker, DatePicker, WebView and dialogs (node kinds 18–20, opcodes 65–73).
//! See docs/native-controls.md. WebKit is reached through the Objective-C runtime
//! because objc2-web-kit 0.3.2 binds WKWebView for macOS only; the runner links
//! WebKit.framework. Without it, web views degrade to empty views.
mod dialog;
mod picker;
mod web;
pub(super) use self::web::remove;
use self::{
    dialog::{dismiss_dialog, show_dialog},
    picker::{
        configure_date, configure_picker, empty_picker, menu_button, style_button,
        NativeDatePicker, PickerHost,
    },
    web::{configure_web, create_web, evaluate, web_command},
};
use super::*;
use crate::native_controls::{self as nc, Action, Dialog, PickerSpec};
use block2::RcBlock;
use objc2::rc::{Allocated, Weak};
use objc2::runtime::{AnyClass, AnyObject, AnyProtocol};
use objc2::{ClassType, Message};
use objc2_foundation::{NSArray, NSDate, NSError, NSObject, NSTimeZone};
use objc2_ui_kit::{
    UIAction, UIAlertAction, UIAlertActionStyle, UIAlertController, UIAlertControllerStyle,
    UIDatePicker, UIDatePickerMode, UIDatePickerStyle, UIMenu, UIMenuElement, UIMenuElementState,
    UIPickerView, UITextField, UITextInputTraits, UIViewController,
};
use std::{
    cell::RefCell,
    ffi::{c_void, CStr},
    ptr::NonNull,
    sync::Arc,
};

fn ns(value: &str) -> Retained<NSString> {
    NSString::from_str(value)
}

// ------------------------------------------------------------- Registry hooks

pub(super) fn create(id: u32, kind: Kind, mtm: MainThreadMarker) -> Retained<UIView> {
    match kind {
        Kind::Picker => Retained::into_super(PickerHost::new(id, mtm)),
        Kind::DatePicker => Retained::into_super(Retained::into_super(Retained::into_super(
            NativeDatePicker::new(id, mtm),
        ))),
        _ => create_web(id, mtm),
    }
}

/// Reconfigures a control when its retained state, style or enablement changed.
pub(super) fn sync(id: u32, view: &UIView, old: Option<&Node>, node: &Node) {
    if old.is_some_and(|old| {
        old.widget == node.widget && old.style == node.style && old.enabled == node.enabled
    }) {
        return;
    }
    match node.kind {
        Kind::Picker => {
            if let Some(host) = view.downcast_ref::<PickerHost>() {
                configure_picker(host, node);
            }
        }
        Kind::DatePicker => {
            if let Some(picker) = view.downcast_ref::<UIDatePicker>() {
                configure_date(picker, node);
            }
        }
        Kind::WebView => configure_web(id, node),
        _ => (),
    }
}

type Measurers = (
    Option<Retained<UIButton>>,
    Option<Retained<UIPickerView>>,
    Option<Retained<UIDatePicker>>,
);
thread_local! {
    static MEASURE: RefCell<Measurers> = const { RefCell::new((None, None, None)) };
}

pub(super) fn measure(node: &Node, constraint: CGSize, mtm: MainThreadMarker) -> CGSize {
    MEASURE.with(|cache| {
        let mut cache = cache.borrow_mut();
        match node.kind {
            Kind::Picker => {
                let fallback = empty_picker();
                let spec = node.widget.picker().unwrap_or(&fallback);
                if spec.style == nc::PICKER_WHEEL {
                    let wheel = cache.1.get_or_insert_with(|| {
                        UIPickerView::initWithFrame(UIPickerView::alloc(mtm), CGRect::ZERO)
                    });
                    let size = wheel.sizeThatFits(constraint);
                    return CGSize::new(size.width.min(constraint.width), size.height);
                }
                let button = cache.0.get_or_insert_with(|| menu_button(mtm));
                // Size for the widest option so selection changes do not relayout.
                let mut size = CGSize::ZERO;
                for (title, placeholder) in std::iter::once((spec.placeholder.as_ref(), true))
                    .chain(
                        spec.items
                            .iter()
                            .take(200)
                            .map(|item| (item.as_ref(), false)),
                    )
                {
                    style_button(
                        button,
                        node,
                        if title.is_empty() { " " } else { title },
                        placeholder,
                    );
                    let fit = button.sizeThatFits(constraint);
                    size = CGSize::new(size.width.max(fit.width), size.height.max(fit.height));
                }
                CGSize::new(size.width.ceil(), size.height.max(34.).ceil())
            }
            Kind::DatePicker => {
                let picker = cache.2.get_or_insert_with(|| {
                    UIDatePicker::initWithFrame(UIDatePicker::alloc(mtm), CGRect::ZERO)
                });
                configure_date(picker, node);
                let mut size = picker.sizeThatFits(constraint);
                if size.width <= 0. || size.height <= 0. {
                    size = picker.intrinsicContentSize();
                }
                CGSize::new(size.width.max(0.).ceil(), size.height.max(0.).ceil())
            }
            _ => CGSize::ZERO,
        }
    })
}

/// Presents committed imperative requests after the view tree is synchronized.
pub(super) fn run(
    actions: Vec<Action>,
    host: &UIView,
    view: impl Fn(u32) -> Option<Retained<UIView>>,
) {
    for action in actions {
        match action {
            Action::ShowDialog(dialog) => {
                let anchor = (dialog.anchor != 0).then(|| view(dialog.anchor)).flatten();
                show_dialog(dialog, host, anchor);
            }
            Action::DismissDialog(request) => dismiss_dialog(request),
            Action::Evaluate {
                id,
                request,
                script,
            } => evaluate(id, request, &script),
            Action::WebCommand {
                id,
                command,
                argument,
            } => web_command(id, command, &argument),
        }
    }
}
