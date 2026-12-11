use super::*;

/// Performs committed imperative requests after the views are synchronized.
pub(in crate::platform::macos) fn perform(actions: Vec<Action>, host: &NSView) {
    for action in actions {
        match action {
            Action::ShowDialog(dialog) => show_dialog(dialog, host),
            Action::DismissDialog(request) => {
                if let Some(alert) = DIALOGS.with(|d| d.borrow_mut().remove(&request)) {
                    // SAFETY: `alert` is the NSAlert removed from the table above and still
                    //         retained here; `window`, `sheetParent` and `endSheet:returnCode:` are
                    //         NSAlert and NSWindow methods whose receivers and arguments are the
                    //         live objects obtained in this block.
                    unsafe {
                        let sheet: Option<Retained<AnyObject>> = msg_send![&*alert, window];
                        let parent: Option<Retained<AnyObject>> =
                            sheet.as_deref().and_then(|s| msg_send![s, sheetParent]);
                        if let (Some(parent), Some(sheet)) = (parent, sheet) {
                            // NSModalResponseAbort: the completion reports a dismissal.
                            let _: () =
                                msg_send![&*parent, endSheet: &*sheet, returnCode: -1001isize];
                        }
                    }
                }
            }
            Action::Evaluate {
                id,
                request,
                script,
            } => {
                let Some(view) = web_view(id) else {
                    nc::emit_script(id, request, false, "web view not found");
                    continue;
                };
                let handler = RcBlock::new(move |result: *mut AnyObject, error: *mut NSError| {
                    // SAFETY: WebKit passes null or a valid NSError that lives for the duration of the callback.
                    if let Some(error) = unsafe { error.as_ref() } {
                        nc::emit_script(
                            id,
                            request,
                            false,
                            &error.localizedDescription().to_string(),
                        );
                        return;
                    }
                    // SAFETY: WebKit passes a null `result` or a valid object that lives for the
                    //         duration of the completion handler.
                    let json = unsafe { result.as_ref() }
                        .and_then(|value| value.downcast_ref::<NSString>())
                        .map(|s| s.to_string())
                        .unwrap_or_else(|| "null".into());
                    nc::emit_script(id, request, true, &json);
                });
                // SAFETY: as above, `result` is null or a valid object for the duration of the callback.
                unsafe {
                    view.evaluateJavaScript_completionHandler(
                        &NSString::from_str(&nc::json_script(&script)),
                        Some(&handler),
                    );
                }
            }
            Action::WebCommand {
                id,
                command,
                argument,
            } => {
                let Some(view) = web_view(id) else { continue };
                // SAFETY: `view` is the live WKWebView for `id`; the navigation selectors take no
                //         arguments (`load` takes the approved URL text) and run on the main
                //         thread.
                unsafe {
                    match command {
                        nc::WEB_BACK => drop(view.goBack()),
                        nc::WEB_FORWARD => drop(view.goForward()),
                        nc::WEB_RELOAD => drop(view.reload()),
                        nc::WEB_STOP => view.stopLoading(),
                        nc::WEB_LOAD_APPROVED => load(id, &view, &argument),
                        _ => (),
                    }
                }
            }
        }
    }
}
pub(super) fn show_dialog(dialog: Dialog, host: &NSView) {
    let request = dialog.request;
    let Some(window) = host.window() else {
        nc::emit_dialog(request, nc::DIALOG_DISMISSED, "");
        return;
    };
    let mtm = host.mtm();
    let class = AnyClass::get(c"NSAlert").expect("NSAlert");
    // SAFETY: `class` is NSAlert and `new` returns a retained, initialised instance.
    let alert: Retained<AnyObject> = unsafe { msg_send![class, new] };
    let accessory: Option<Retained<NSTextField>> = dialog.input.then(|| {
        let frame = CGRect::new(CGPoint::ZERO, CGSize::new(260., 24.));
        let field = if dialog.secure {
            Retained::into_super(objc2_app_kit::NSSecureTextField::initWithFrame(
                objc2_app_kit::NSSecureTextField::alloc(mtm),
                frame,
            ))
        } else {
            NSTextField::initWithFrame(NSTextField::alloc(mtm), frame)
        };
        field.setStringValue(&NSString::from_str(&dialog.initial));
        field.setPlaceholderString(Some(&NSString::from_str(&dialog.placeholder)));
        field
    });
    // SAFETY: `alert` is the live NSAlert created above; each selector takes live NSString,
    //         NSButton or NSView arguments created in this block, `setHasDestructiveAction:` is
    //         sent only after a `respondsToSelector` check, and the main thread owns all of it.
    unsafe {
        // Sheets show a title; an action sheet without one uses its message.
        let (title, detail) = if dialog.title.is_empty() {
            (dialog.message.as_str(), "")
        } else {
            (dialog.title.as_str(), dialog.message.as_str())
        };
        let _: () = msg_send![&*alert, setMessageText: &*NSString::from_str(title)];
        let _: () = msg_send![&*alert, setInformativeText: &*NSString::from_str(detail)];
        for button in &dialog.buttons {
            let native: Retained<NSButton> =
                msg_send![&*alert, addButtonWithTitle: &*NSString::from_str(&button.label)];
            match button.role {
                // Escape cancels; Return then falls to no button if cancel was first.
                nc::ROLE_CANCEL => native.setKeyEquivalent(&NSString::from_str("\u{1b}")),
                nc::ROLE_DESTRUCTIVE => {
                    if native.respondsToSelector(sel!(setHasDestructiveAction:)) {
                        let _: () = msg_send![&*native, setHasDestructiveAction: true];
                    }
                }
                _ => (),
            }
        }
        if let Some(field) = &accessory {
            let _: () = msg_send![&*alert, setAccessoryView: &**field];
        }
    }
    let field = accessory.clone();
    let count = dialog.buttons.len() as isize;
    let handler = RcBlock::new(move |response: isize| {
        DIALOGS.with(|d| d.borrow_mut().remove(&request));
        let text = field
            .as_ref()
            .map(|f| f.stringValue().to_string())
            .unwrap_or_default();
        // NSAlertFirstButtonReturn is 1000; other responses are dismissals.
        let index = response - 1000;
        let value = if (0..count).contains(&index) {
            index as f32
        } else {
            nc::DIALOG_DISMISSED
        };
        nc::emit_dialog(request, value, &text);
    });
    DIALOGS.with(|d| d.borrow_mut().insert(request, alert.clone()));
    // SAFETY: `alert`, `window` and `handler` are live for the call and the sheet retains the
    //         handler block; `beginSheetModalForWindow:completionHandler:` takes exactly these two
    //         objects, and `accessory` is a live NSTextField.
    unsafe {
        let _: () =
            msg_send![&*alert, beginSheetModalForWindow: &*window, completionHandler: &*handler];
        if let Some(field) = &accessory {
            let alert_window: Option<Retained<objc2_app_kit::NSWindow>> =
                msg_send![&*alert, window];
            if let Some(alert_window) = alert_window {
                alert_window.makeFirstResponder(Some(field));
            }
        }
    }
    nc::emit_dialog(request, nc::DIALOG_PRESENTED, "");
}
