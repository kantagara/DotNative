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

objc2::extern_class!(
    #[unsafe(super(NSButton, NSControl, NSView, NSResponder, NSObject))]
    #[thread_kind = MainThreadOnly]
    #[name = "NSPopUpButton"]
    struct AppKitPopUpButton;
);
objc2::extern_class!(
    #[unsafe(super(NSControl, NSView, NSResponder, NSObject))]
    #[thread_kind = MainThreadOnly]
    #[name = "NSDatePicker"]
    struct AppKitDatePicker;
);

struct PickerState {
    id: u32,
    /// 1 while a placeholder item occupies index 0.
    offset: Cell<isize>,
}
define_class!(
    #[unsafe(super(AppKitPopUpButton, NSButton, NSControl, NSView, NSResponder, NSObject))]
    #[thread_kind = MainThreadOnly]
    #[name = "DotNativeMacPicker"]
    #[ivars = PickerState]
    struct NativePicker;
    impl NativePicker {
        #[unsafe(method(dotnativeSelect:))]
        fn selected(&self, _sender: Option<&AnyObject>) {
            let index: isize = unsafe { msg_send![self, indexOfSelectedItem] };
            let value = index - self.ivars().offset.get();
            if value >= 0 {
                nc::emit_picker(self.ivars().id, value as i32);
            }
        }
    }
);
impl NativePicker {
    fn make(id: u32, mtm: MainThreadMarker) -> Retained<Self> {
        let allocated = Self::alloc(mtm).set_ivars(PickerState {
            id,
            offset: Cell::new(0),
        });
        let view: Retained<Self> =
            unsafe { msg_send![super(allocated), initWithFrame: CGRect::ZERO, pullsDown: false] };
        unsafe {
            view.setTarget(Some(&view));
            view.setAction(Some(sel!(dotnativeSelect:)));
        }
        view
    }
}

struct DateState {
    id: u32,
    spec: Cell<DateSpec>,
}
define_class!(
    #[unsafe(super(AppKitDatePicker, NSControl, NSView, NSResponder, NSObject))]
    #[thread_kind = MainThreadOnly]
    #[name = "DotNativeMacDatePicker"]
    #[ivars = DateState]
    struct NativeDate;
    impl NativeDate {
        #[unsafe(method(dotnativeDate:))]
        fn changed(&self, _sender: Option<&AnyObject>) {
            let date: Option<Retained<AnyObject>> = unsafe { msg_send![self, dateValue] };
            let Some(date) = date else { return };
            let seconds: f64 = unsafe { msg_send![&*date, timeIntervalSince1970] };
            let spec = self.ivars().spec.get();
            nc::emit_date(self.ivars().id, spec.from_unix_millis(seconds * 1000.));
        }
    }
);
impl NativeDate {
    fn make(id: u32, mtm: MainThreadMarker) -> Retained<Self> {
        let allocated = Self::alloc(mtm).set_ivars(DateState {
            id,
            spec: Cell::new(DateSpec::default()),
        });
        let view: Retained<Self> =
            unsafe { msg_send![super(allocated), initWithFrame: CGRect::ZERO] };
        unsafe {
            view.setTarget(Some(&view));
            view.setAction(Some(sel!(dotnativeDate:)));
        }
        view
    }
}

fn url_string(url: Option<Retained<NSURL>>) -> String {
    url.and_then(|url| url.absoluteString())
        .map(|s| s.to_string())
        .unwrap_or_default()
}

define_class!(
    #[unsafe(super(NSObject))]
    #[thread_kind = MainThreadOnly]
    #[name = "DotNativeMacWebDelegate"]
    #[ivars = u32]
    struct WebDelegate;
    unsafe impl NSObjectProtocol for WebDelegate {}
    unsafe impl WKNavigationDelegate for WebDelegate {
        #[unsafe(method(webView:decidePolicyForNavigationAction:decisionHandler:))]
        fn decide(
            &self,
            _web: &WKWebView,
            action: &WKNavigationAction,
            handler: &block2::DynBlock<dyn Fn(WKNavigationActionPolicy)>,
        ) {
            let main = unsafe { action.targetFrame() }.is_none_or(|frame| unsafe { frame.isMainFrame() });
            let url = url_string(unsafe { action.request() }.URL());
            let allow = !main || nc::decide_navigation(*self.ivars(), &url);
            handler.call((if allow {
                WKNavigationActionPolicy::Allow
            } else {
                WKNavigationActionPolicy::Cancel
            },));
        }
        #[unsafe(method(webView:didStartProvisionalNavigation:))]
        fn started(&self, web: &WKWebView, _navigation: Option<&WKNavigation>) {
            nc::emit_web(*self.ivars(), nc::EVENT_WEB_STARTED, &url_string(unsafe { web.URL() }));
        }
        #[unsafe(method(webView:didFinishNavigation:))]
        fn finished(&self, web: &WKWebView, _navigation: Option<&WKNavigation>) {
            nc::emit_web(*self.ivars(), nc::EVENT_WEB_FINISHED, &url_string(unsafe { web.URL() }));
        }
        #[unsafe(method(webView:didFailNavigation:withError:))]
        fn failed(&self, web: &WKWebView, _navigation: Option<&WKNavigation>, error: &NSError) {
            report_failure(*self.ivars(), web, error);
        }
        #[unsafe(method(webView:didFailProvisionalNavigation:withError:))]
        fn failed_provisional(&self, web: &WKWebView, _navigation: Option<&WKNavigation>, error: &NSError) {
            report_failure(*self.ivars(), web, error);
        }
    }
    unsafe impl WKScriptMessageHandler for WebDelegate {
        #[unsafe(method(userContentController:didReceiveScriptMessage:))]
        fn message(&self, _controller: &WKUserContentController, message: &WKScriptMessage) {
            let id = *self.ivars();
            if !unsafe { message.frameInfo().isMainFrame() } {
                return;
            }
            let url = url_string(unsafe { message.webView() }.and_then(|web| unsafe { web.URL() }));
            if !nc::bridge_allows(id, &url) {
                return;
            }
            let body = unsafe { message.body() };
            let text: Option<Retained<NSString>> = unsafe { msg_send![&*body, description] };
            nc::emit_message(id, &text.map(|t| t.to_string()).unwrap_or_default());
        }
    }
    impl WebDelegate {
        #[unsafe(method(observeValueForKeyPath:ofObject:change:context:))]
        fn observe(
            &self,
            _key: Option<&NSString>,
            object: Option<&AnyObject>,
            _change: Option<&AnyObject>,
            _context: *mut c_void,
        ) {
            let Some(web) = object.and_then(|o| o.downcast_ref::<WKWebView>()) else {
                return;
            };
            let url = url_string(unsafe { web.URL() });
            if !url.is_empty() {
                nc::emit_web(*self.ivars(), nc::EVENT_WEB_URL, &url);
            }
        }
    }
);
impl WebDelegate {
    fn make(id: u32, mtm: MainThreadMarker) -> Retained<Self> {
        let allocated = Self::alloc(mtm).set_ivars(id);
        unsafe { msg_send![super(allocated), init] }
    }
}

fn report_failure(id: u32, web: &WKWebView, error: &NSError) {
    // -999: a newer navigation (or our own policy cancel) replaced this one.
    if error.code() == -999 {
        return;
    }
    let url = error
        .userInfo()
        .objectForKey(&NSString::from_str("NSErrorFailingURLStringKey"))
        .and_then(|value| value.downcast::<NSString>().ok())
        .map(|s| s.to_string())
        .unwrap_or_else(|| url_string(unsafe { web.URL() }));
    nc::emit_web_failed(
        id,
        error.code() as i64,
        &url,
        &error.localizedDescription().to_string(),
    );
}

struct WebState {
    view: Retained<WKWebView>,
    delegate: Retained<WebDelegate>,
    revision: Option<u32>,
    bridge: String,
}
thread_local! {
    static WEBS: RefCell<HashMap<u32, WebState>> = RefCell::new(HashMap::new());
    static DIALOGS: RefCell<HashMap<u32, Retained<AnyObject>>> = RefCell::new(HashMap::new());
    static MEASURE: RefCell<Option<(Retained<NativePicker>, Retained<NativeDate>)>> = const { RefCell::new(None) };
}

fn make_web(id: u32, mtm: MainThreadMarker) -> Retained<NSView> {
    let configuration = unsafe { WKWebViewConfiguration::new(mtm) };
    let view: Retained<WKWebView> = unsafe {
        msg_send![WKWebView::alloc(mtm), initWithFrame: CGRect::ZERO, configuration: &*configuration]
    };
    let delegate = WebDelegate::make(id, mtm);
    unsafe {
        view.setNavigationDelegate(Some(ProtocolObject::from_ref(&*delegate)));
        let _: () = msg_send![&*view, addObserver: &*delegate, forKeyPath: &*NSString::from_str("URL"), options: 0usize, context: std::ptr::null_mut::<c_void>()];
    }
    let result = Retained::into_super(view.clone());
    WEBS.with(|w| {
        if let Some(old) = w.borrow_mut().insert(
            id,
            WebState {
                view,
                delegate,
                revision: None,
                bridge: String::new(),
            },
        ) {
            detach(old);
        }
    });
    result
}

fn detach(state: WebState) {
    unsafe {
        let _: () = msg_send![&*state.view, removeObserver: &*state.delegate, forKeyPath: &*NSString::from_str("URL")];
        state.view.setNavigationDelegate(None);
        state.view.stopLoading();
        let controller = state.view.configuration().userContentController();
        controller.removeAllScriptMessageHandlers();
        controller.removeAllUserScripts();
    }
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

fn configure_picker(view: &AppKitPopUpButton, node: &Node, state: Option<&PickerState>) {
    let spec = node.widget.picker().cloned().unwrap_or(nc::PickerSpec {
        selected: -1,
        style: 0,
        placeholder: "".into(),
        items: std::sync::Arc::from([]),
    });
    unsafe {
        let _: () = msg_send![view, removeAllItems];
        let menu: Retained<AnyObject> = msg_send![view, menu];
        let empty = NSString::from_str("");
        let add = |title: &str| {
            let _: Option<Retained<AnyObject>> = msg_send![&*menu, addItemWithTitle: &*NSString::from_str(title), action: None::<objc2::runtime::Sel>, keyEquivalent: &*empty];
        };
        let offset = if spec.selected < 0 { 1 } else { 0 };
        if offset == 1 {
            add(&spec.placeholder);
        }
        for item in spec.items.iter() {
            add(item);
        }
        if let Some(state) = state {
            state.offset.set(offset);
        }
        let _: () = msg_send![view, selectItemAtIndex: spec.selected.max(-1) as isize + offset];
    }
}

fn date(millis: f64) -> Retained<AnyObject> {
    let class = AnyClass::get(c"NSDate").expect("NSDate");
    unsafe { msg_send![class, dateWithTimeIntervalSince1970: millis / 1000.] }
}

fn configure_date(view: &AppKitDatePicker, spec: DateSpec) {
    // NSDatePickerElementFlags: hour+minute 0x0c, year+month+day 0xe0.
    let elements: usize = match spec.mode {
        nc::DATE_MODE_TIME => 0x0c,
        nc::DATE_MODE_DATE => 0xe0,
        _ => 0xec,
    };
    // NSDatePickerStyle: 0 text field and stepper, 1 clock and calendar.
    let style: usize = if spec.style == nc::DATE_STYLE_INLINE {
        1
    } else {
        0
    };
    let zone_class = AnyClass::get(c"NSTimeZone").expect("NSTimeZone");
    let zone: Option<Retained<AnyObject>> = unsafe {
        if spec.mode == nc::DATE_MODE_DATE_TIME {
            msg_send![zone_class, localTimeZone]
        } else {
            msg_send![zone_class, timeZoneWithName: &*NSString::from_str("UTC")]
        }
    };
    let bound = |value: Option<i64>| value.map(|v| date(spec.unix_millis(v)));
    unsafe {
        let _: () = msg_send![view, setDatePickerStyle: style];
        let _: () = msg_send![view, setDatePickerElements: elements];
        let _: () = msg_send![view, setTimeZone: zone.as_deref()];
        let _: () = msg_send![view, setMinDate: bound(spec.min).as_deref()];
        let _: () = msg_send![view, setMaxDate: bound(spec.max).as_deref()];
        let _: () = msg_send![view, setDateValue: &*date(spec.unix_millis(spec.value))];
    }
}

fn configure_web(id: u32, node: &Node) {
    let spec = node.widget.web();
    nc::register_web(id, spec.clone());
    WEBS.with(|w| {
        let mut w = w.borrow_mut();
        let Some(state) = w.get_mut(&id) else { return };
        let view = &state.view;
        unsafe {
            let configuration = view.configuration();
            let preferences = configuration.defaultWebpagePreferences();
            preferences.setAllowsContentJavaScript(spec.javascript);
            if state.bridge != *spec.bridge {
                let controller = configuration.userContentController();
                if !state.bridge.is_empty() {
                    controller
                        .removeScriptMessageHandlerForName(&NSString::from_str(&state.bridge));
                }
                controller.removeAllUserScripts();
                if !spec.bridge.is_empty() {
                    controller.addScriptMessageHandler_name(
                        ProtocolObject::from_ref(&*state.delegate),
                        &NSString::from_str(&spec.bridge),
                    );
                    let script = WKUserScript::initWithSource_injectionTime_forMainFrameOnly(
                        WKUserScript::alloc(view.mtm()),
                        &NSString::from_str(&nc::webkit_bridge_script(&spec.bridge)),
                        WKUserScriptInjectionTime::AtDocumentStart,
                        true,
                    );
                    controller.addUserScript(&script);
                }
                state.bridge = spec.bridge.to_string();
            }
            if state.revision != Some(spec.revision) {
                state.revision = Some(spec.revision);
                match spec.source {
                    nc::SOURCE_URL => load(id, view, &spec.content),
                    nc::SOURCE_HTML => {
                        let base = (!spec.base_url.is_empty())
                            .then(|| NSURL::URLWithString(&NSString::from_str(&spec.base_url)))
                            .flatten();
                        if !spec.base_url.is_empty() {
                            nc::approve_once(id, &spec.base_url);
                        }
                        view.loadHTMLString_baseURL(
                            &NSString::from_str(&spec.content),
                            base.as_deref(),
                        );
                    }
                    _ => load(id, view, "about:blank"),
                }
            }
        }
    });
}

fn load(id: u32, view: &WKWebView, url: &str) {
    let Some(target) = NSURL::URLWithString(&NSString::from_str(url)) else {
        return;
    };
    nc::approve_once(id, url);
    unsafe {
        view.loadRequest(&NSURLRequest::requestWithURL(&target));
    }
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

fn web_view(id: u32) -> Option<Retained<WKWebView>> {
    WEBS.with(|w| w.borrow().get(&id).map(|state| state.view.clone()))
}

/// Performs committed imperative requests after the views are synchronized.
pub(super) fn perform(actions: Vec<Action>, host: &NSView) {
    for action in actions {
        match action {
            Action::ShowDialog(dialog) => show_dialog(dialog, host),
            Action::DismissDialog(request) => {
                if let Some(alert) = DIALOGS.with(|d| d.borrow_mut().remove(&request)) {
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
                    if let Some(error) = unsafe { error.as_ref() } {
                        nc::emit_script(
                            id,
                            request,
                            false,
                            &error.localizedDescription().to_string(),
                        );
                        return;
                    }
                    let json = unsafe { result.as_ref() }
                        .and_then(|value| value.downcast_ref::<NSString>())
                        .map(|s| s.to_string())
                        .unwrap_or_else(|| "null".into());
                    nc::emit_script(id, request, true, &json);
                });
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

fn show_dialog(dialog: Dialog, host: &NSView) {
    let request = dialog.request;
    let Some(window) = host.window() else {
        nc::emit_dialog(request, nc::DIALOG_DISMISSED, "");
        return;
    };
    let mtm = host.mtm();
    let class = AnyClass::get(c"NSAlert").expect("NSAlert");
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
