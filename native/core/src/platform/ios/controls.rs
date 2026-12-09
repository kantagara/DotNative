//! UIKit Picker, DatePicker, WebView and dialogs (node kinds 18–20, opcodes 65–73).
//! See docs/native-controls.md. WebKit is reached through the Objective-C runtime
//! because objc2-web-kit 0.3.2 binds WKWebView for macOS only; the runner links
//! WebKit.framework. Without it, web views degrade to empty views.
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

// ---------------------------------------------------------------- Picker

pub(super) struct PickerIvars {
    id: u32,
    items: RefCell<Vec<Retained<NSString>>>,
    style: Cell<Option<u8>>,
    button: RefCell<Option<Retained<UIButton>>>,
    wheel: RefCell<Option<Retained<UIPickerView>>>,
}
define_class!(
    #[unsafe(super(UIView))]
    #[thread_kind=MainThreadOnly]
    #[name="DotNativePickerHost"]
    #[ivars=PickerIvars]
    pub(super) struct PickerHost;
    impl PickerHost {
        #[unsafe(method(numberOfComponentsInPickerView:))]
        fn components(&self, _picker: &UIPickerView) -> NSInteger { 1 }
        #[unsafe(method(pickerView:numberOfRowsInComponent:))]
        fn rows(&self, _picker: &UIPickerView, _component: NSInteger) -> NSInteger {
            self.ivars().items.borrow().len() as NSInteger
        }
        #[unsafe(method_id(pickerView:titleForRow:forComponent:))]
        fn title(&self, _picker: &UIPickerView, row: NSInteger, _component: NSInteger) -> Option<Retained<NSString>> {
            self.ivars().items.borrow().get(row as usize).cloned()
        }
        #[unsafe(method(pickerView:didSelectRow:inComponent:))]
        fn selected(&self, _picker: &UIPickerView, row: NSInteger, _component: NSInteger) {
            nc::emit_picker(self.ivars().id, row as i32);
        }
    }
);
impl PickerHost {
    fn new(id: u32, mtm: MainThreadMarker) -> Retained<Self> {
        let allocated = Self::alloc(mtm).set_ivars(PickerIvars {
            id,
            items: RefCell::new(Vec::new()),
            style: Cell::new(None),
            button: RefCell::new(None),
            wheel: RefCell::new(None),
        });
        unsafe { msg_send![super(allocated), initWithFrame: CGRect::ZERO] }
    }
}

fn empty_picker() -> PickerSpec {
    PickerSpec {
        selected: -1,
        style: nc::PICKER_MENU,
        placeholder: Arc::from(""),
        items: Arc::from([]),
    }
}

fn menu_button(mtm: MainThreadMarker) -> Retained<UIButton> {
    let button = UIButton::buttonWithType(UIButtonType::System, mtm);
    button
        .setContentHorizontalAlignment(objc2_ui_kit::UIControlContentHorizontalAlignment::Leading);
    button.setImage_forState(
        UIImage::systemImageNamed(&ns("chevron.up.chevron.down")).as_deref(),
        UIControlState::Normal,
    );
    // Trailing chevron, like a native pop-up button.
    button.setSemanticContentAttribute(objc2_ui_kit::UISemanticContentAttribute::ForceRightToLeft);
    button
}

fn style_button(button: &UIButton, node: &Node, title: &str, placeholder: bool) {
    button.setTitle_forState(Some(&ns(title)), UIControlState::Normal);
    let [r, g, b, a] = node.style.foreground;
    let alpha = if placeholder { a / 2 } else { a };
    button.setTitleColor_forState(Some(&color([r, g, b, alpha])), UIControlState::Normal);
    if let Some(label) = button.titleLabel() {
        unsafe {
            label.setFont(Some(&UIFont::systemFontOfSize(
                node.style.font_size as CGFloat,
            )))
        };
    }
}

fn configure_picker(host: &PickerHost, node: &Node) {
    let mtm = host.mtm();
    let fallback = empty_picker();
    let spec = node.widget.picker().unwrap_or(&fallback);
    let ivars = host.ivars();
    *ivars.items.borrow_mut() = spec.items.iter().map(|item| ns(item)).collect();
    let wheel = spec.style == nc::PICKER_WHEEL;
    if ivars.style.get() != Some(spec.style) {
        if let Some(old) = ivars.button.borrow_mut().take() {
            old.removeFromSuperview();
        }
        if let Some(old) = ivars.wheel.borrow_mut().take() {
            old.removeFromSuperview();
        }
        let child: Retained<UIView> = if wheel {
            let picker = UIPickerView::initWithFrame(UIPickerView::alloc(mtm), host.bounds());
            unsafe {
                let _: () = msg_send![&picker, setDataSource: host];
                let _: () = msg_send![&picker, setDelegate: host];
            }
            *ivars.wheel.borrow_mut() = Some(picker.clone());
            Retained::into_super(picker)
        } else {
            let button = menu_button(mtm);
            *ivars.button.borrow_mut() = Some(button.clone());
            Retained::into_super(Retained::into_super(button))
        };
        child.setAutoresizingMask(
            UIViewAutoresizing::FlexibleWidth | UIViewAutoresizing::FlexibleHeight,
        );
        child.setFrame(host.bounds());
        host.addSubview(&child);
        ivars.style.set(Some(spec.style));
    }
    if let Some(picker) = ivars.wheel.borrow().as_ref() {
        picker.reloadAllComponents();
        if spec.selected >= 0 {
            picker.selectRow_inComponent_animated(spec.selected as NSInteger, 0, false);
        }
        picker.setUserInteractionEnabled(node.enabled);
        picker.setAlpha(if node.enabled { 1. } else { 0.5 });
    }
    if let Some(button) = ivars.button.borrow().as_ref() {
        let id = ivars.id;
        let actions: Vec<Retained<UIMenuElement>> = ivars
            .items
            .borrow()
            .iter()
            .enumerate()
            .map(|(index, title)| {
                let handler = RcBlock::new(move |_action: NonNull<UIAction>| {
                    nc::emit_picker(id, index as i32);
                });
                // SAFETY: UIKit copies the handler block.
                let action = unsafe {
                    UIAction::actionWithTitle_image_identifier_handler(
                        title,
                        None,
                        None,
                        RcBlock::as_ptr(&handler),
                        mtm,
                    )
                };
                if index as i32 == spec.selected {
                    action.setState(UIMenuElementState::On);
                }
                Retained::into_super(action)
            })
            .collect();
        let menu = UIMenu::menuWithChildren(&NSArray::from_retained_slice(&actions), mtm);
        button.setMenu(Some(&menu));
        button.setShowsMenuAsPrimaryAction(true);
        let (title, placeholder) = match spec.items.get(spec.selected.max(0) as usize) {
            Some(item) if spec.selected >= 0 => (item.as_ref(), false),
            _ => (spec.placeholder.as_ref(), true),
        };
        style_button(button, node, title, placeholder);
        button.setEnabled(node.enabled);
    }
}

// ------------------------------------------------------------ DatePicker

pub(super) struct DateIvars {
    id: u32,
    spec: Cell<nc::DateSpec>,
}
define_class!(
    #[unsafe(super(UIDatePicker))]
    #[thread_kind=MainThreadOnly]
    #[name="DotNativeDatePicker"]
    #[ivars=DateIvars]
    pub(super) struct NativeDatePicker;
    impl NativeDatePicker {
        #[unsafe(method(dotnativeDate:))]
        fn changed(&self, _sender: &UIDatePicker) {
            let spec = self.ivars().spec.get();
            let millis = self.date().timeIntervalSince1970() * 1000.;
            nc::emit_date(self.ivars().id, spec.from_unix_millis(millis));
        }
    }
);
impl NativeDatePicker {
    fn new(id: u32, mtm: MainThreadMarker) -> Retained<Self> {
        let allocated = Self::alloc(mtm).set_ivars(DateIvars {
            id,
            spec: Cell::new(nc::DateSpec::default()),
        });
        let picker: Retained<Self> =
            unsafe { msg_send![super(allocated), initWithFrame: CGRect::ZERO] };
        unsafe {
            picker.addTarget_action_forControlEvents(
                Some(&picker),
                sel!(dotnativeDate:),
                UIControlEvents::ValueChanged,
            );
        }
        picker
    }
}

fn configure_date(picker: &UIDatePicker, node: &Node) {
    let spec = node.widget.date();
    if let Some(native) = picker.downcast_ref::<NativeDatePicker>() {
        native.ivars().spec.set(spec);
    }
    picker.setDatePickerMode(match spec.mode {
        nc::DATE_MODE_DATE => UIDatePickerMode::Date,
        nc::DATE_MODE_TIME => UIDatePickerMode::Time,
        _ => UIDatePickerMode::DateAndTime,
    });
    picker.setPreferredDatePickerStyle(match spec.style {
        nc::DATE_STYLE_INLINE => UIDatePickerStyle::Inline,
        nc::DATE_STYLE_WHEELS => UIDatePickerStyle::Wheels,
        _ => UIDatePickerStyle::Compact,
    });
    // Date and time values are UTC calendar fields; instants display locally.
    let zone = if spec.mode == nc::DATE_MODE_DATE_TIME {
        NSTimeZone::localTimeZone()
    } else {
        NSTimeZone::timeZoneForSecondsFromGMT(0)
    };
    picker.setTimeZone(Some(&zone));
    let date = |value: i64| NSDate::dateWithTimeIntervalSince1970(spec.unix_millis(value) / 1000.);
    picker.setMinimumDate(spec.min.map(date).as_deref());
    picker.setMaximumDate(spec.max.map(date).as_deref());
    picker.setDate_animated(&date(spec.value), false);
}

// --------------------------------------------------------------- WebView

pub(super) struct WebIvars {
    id: u32,
}
define_class!(
    #[unsafe(super(NSObject))]
    #[thread_kind=MainThreadOnly]
    #[name="DotNativeWebDelegate"]
    #[ivars=WebIvars]
    pub(super) struct WebDelegate;
    impl WebDelegate {
        #[unsafe(method(webView:decidePolicyForNavigationAction:preferences:decisionHandler:))]
        fn decide(
            &self,
            web: &AnyObject,
            action: &AnyObject,
            preferences: &AnyObject,
            handler: &block2::DynBlock<dyn Fn(NSInteger, *mut AnyObject)>,
        ) {
            let id = self.ivars().id;
            let javascript = WEBS.with(|w| {
                w.try_borrow()
                    .ok()
                    .and_then(|w| w.get(&id).map(|state| state.javascript))
                    .unwrap_or(true)
            });
            let preferences_ptr = preferences as *const AnyObject as *mut AnyObject;
            unsafe {
                let _: () = msg_send![preferences, setAllowsContentJavaScript: javascript];
            }
            let target: *mut AnyObject = unsafe { msg_send![action, targetFrame] };
            let main = target.is_null() || unsafe { msg_send![target, isMainFrame] };
            let request: *mut AnyObject = unsafe { msg_send![action, request] };
            let url = unsafe { url_string(msg_send![request, URL]) };
            if !main {
                handler.call((1, preferences_ptr));
                return;
            }
            if !nc::decide_navigation(id, &url) {
                handler.call((0, preferences_ptr));
                return;
            }
            if target.is_null() {
                // target=_blank: keep the navigation inside this view.
                nc::approve_once(id, &url);
                unsafe {
                    let _: *mut AnyObject = msg_send![web, loadRequest: request];
                }
                handler.call((0, preferences_ptr));
                return;
            }
            handler.call((1, preferences_ptr));
        }
        #[unsafe(method(webView:didStartProvisionalNavigation:))]
        fn started(&self, web: &AnyObject, _navigation: *mut AnyObject) {
            nc::emit_web(self.ivars().id, nc::EVENT_WEB_STARTED, &web_url(web));
        }
        #[unsafe(method(webView:didFinishNavigation:))]
        fn finished(&self, web: &AnyObject, _navigation: *mut AnyObject) {
            nc::emit_web(self.ivars().id, nc::EVENT_WEB_FINISHED, &web_url(web));
        }
        #[unsafe(method(webView:didFailProvisionalNavigation:withError:))]
        fn failed_provisional(&self, web: &AnyObject, _navigation: *mut AnyObject, error: &NSError) {
            report_failure(self.ivars().id, web, error);
        }
        #[unsafe(method(webView:didFailNavigation:withError:))]
        fn failed(&self, web: &AnyObject, _navigation: *mut AnyObject, error: &NSError) {
            report_failure(self.ivars().id, web, error);
        }
        #[unsafe(method(webViewWebContentProcessDidTerminate:))]
        fn terminated(&self, web: &AnyObject) {
            nc::emit_web_failed(self.ivars().id, -1, &web_url(web), "web content process terminated");
        }
        #[unsafe(method(observeValueForKeyPath:ofObject:change:context:))]
        fn observed(&self, key: Option<&NSString>, object: Option<&AnyObject>, _change: *mut AnyObject, _context: *mut c_void) {
            if let (Some(key), Some(web)) = (key, object) {
                if key.to_string() == "URL" {
                    nc::emit_web(self.ivars().id, nc::EVENT_WEB_URL, &web_url(web));
                }
            }
        }
        #[unsafe(method(userContentController:didReceiveScriptMessage:))]
        fn message(&self, _controller: &AnyObject, message: &AnyObject) {
            let id = self.ivars().id;
            let frame: *mut AnyObject = unsafe { msg_send![message, frameInfo] };
            if frame.is_null() || !unsafe { msg_send![frame, isMainFrame] } {
                return;
            }
            let web: *mut AnyObject = unsafe { msg_send![message, webView] };
            let Some(web) = (unsafe { web.as_ref() }) else { return };
            if !nc::bridge_allows(id, &web_url(web)) {
                return;
            }
            let body: *mut AnyObject = unsafe { msg_send![message, body] };
            let Some(body) = (unsafe { body.as_ref() }) else { return };
            let is_string: bool = unsafe { msg_send![body, isKindOfClass: NSString::class()] };
            if is_string {
                let text: &NSString = unsafe { &*(body as *const AnyObject as *const NSString) };
                nc::emit_message(id, &text.to_string());
            }
        }
    }
);
impl WebDelegate {
    fn new(id: u32, mtm: MainThreadMarker) -> Retained<Self> {
        let allocated = Self::alloc(mtm).set_ivars(WebIvars { id });
        let delegate: Retained<Self> = unsafe { msg_send![super(allocated), init] };
        declare_protocols();
        delegate
    }
}

/// WebKit dispatches by selector; declare conformance as well for APIs that check it.
fn declare_protocols() {
    thread_local! { static DONE: Cell<bool> = const { Cell::new(false) }; }
    if DONE.with(|done| done.replace(true)) {
        return;
    }
    let class = WebDelegate::class() as *const AnyClass as *mut AnyClass;
    for name in [c"WKNavigationDelegate", c"WKScriptMessageHandler"] {
        if let Some(protocol) = AnyProtocol::get(name) {
            unsafe { objc2::ffi::class_addProtocol(class, protocol) };
        }
    }
}

fn report_failure(id: u32, web: &AnyObject, error: &NSError) {
    let code = error.code();
    let domain = error.domain().to_string();
    // Our own policy cancellations: NSURLErrorCancelled and WebKit's
    // "frame load interrupted by policy change".
    if (domain == "NSURLErrorDomain" && code == -999)
        || (domain == "WebKitErrorDomain" && code == 102)
    {
        return;
    }
    let failing = error
        .userInfo()
        .objectForKey(&ns("NSErrorFailingURLStringKey"))
        .and_then(|value| value.downcast::<NSString>().ok())
        .map(|value| value.to_string())
        .unwrap_or_else(|| web_url(web));
    nc::emit_web_failed(
        id,
        code as i64,
        &failing,
        &error.localizedDescription().to_string(),
    );
}

/// `absoluteString` of an NSURL pointer; empty for nil.
unsafe fn url_string(url: *mut AnyObject) -> String {
    let Some(url) = (unsafe { url.as_ref() }) else {
        return String::new();
    };
    let text: Option<Retained<NSString>> = unsafe { msg_send![url, absoluteString] };
    text.map(|t| t.to_string()).unwrap_or_default()
}
fn web_url(web: &AnyObject) -> String {
    unsafe { url_string(msg_send![web, URL]) }
}
fn ns_url(value: &str) -> Option<Retained<AnyObject>> {
    unsafe { msg_send![AnyClass::get(c"NSURL")?, URLWithString: &*ns(value)] }
}

struct WebState {
    view: Retained<UIView>,
    delegate: Retained<WebDelegate>,
    revision: Option<u32>,
    bridge: String,
    javascript: bool,
}
thread_local! { static WEBS: RefCell<HashMap<u32, WebState>> = RefCell::new(HashMap::new()); }

fn class(name: &CStr) -> Option<&'static AnyClass> {
    AnyClass::get(name)
}

fn create_web(id: u32, mtm: MainThreadMarker) -> Retained<UIView> {
    let (Some(web_class), Some(config_class)) =
        (class(c"WKWebView"), class(c"WKWebViewConfiguration"))
    else {
        super::sf_symbols::warn_once("ios:webkit", || {
            "WebKit.framework is not linked; WebView renders empty".into()
        });
        return UIView::initWithFrame(UIView::alloc(mtm), CGRect::ZERO);
    };
    let delegate = WebDelegate::new(id, mtm);
    let web: Retained<UIView> = unsafe {
        let config: Retained<AnyObject> = msg_send![config_class, new];
        let allocated: Allocated<UIView> = msg_send![web_class, alloc];
        let web: Retained<UIView> =
            msg_send![allocated, initWithFrame: CGRect::ZERO, configuration: &*config];
        let _: () = msg_send![&web, setNavigationDelegate: &*delegate];
        let _: () = msg_send![&web, addObserver: &*delegate, forKeyPath: &*ns("URL"), options: 1usize, context: std::ptr::null_mut::<c_void>()];
        web
    };
    WEBS.with(|w| {
        w.borrow_mut().insert(
            id,
            WebState {
                view: web.clone(),
                delegate,
                revision: None,
                bridge: String::new(),
                javascript: true,
            },
        )
    });
    web
}

fn content_controller(web: &UIView) -> Retained<AnyObject> {
    unsafe {
        let config: Retained<AnyObject> = msg_send![web, configuration];
        msg_send![&config, userContentController]
    }
}

/// Approves the URL as written plus the forms WebKit may normalize it to.
fn approve_load(id: u32, url: &str) {
    nc::approve_once(id, url);
    if let Some(normalized) =
        ns_url(url).map(|u| unsafe { url_string(Retained::as_ptr(&u) as *mut _) })
    {
        if normalized != url {
            nc::approve_once(id, &normalized);
        }
    }
    if let Some((_, rest)) = url.split_once("://") {
        if !rest.contains('/') {
            nc::approve_once(id, &format!("{url}/"));
        }
    }
}

fn load_url(id: u32, web: &UIView, url: &str) {
    approve_load(id, url);
    let (Some(url), Some(request_class)) = (ns_url(url), class(c"NSURLRequest")) else {
        return;
    };
    unsafe {
        let request: Retained<AnyObject> = msg_send![request_class, requestWithURL: &*url];
        let _: *mut AnyObject = msg_send![web, loadRequest: &*request];
    }
}

fn evaluate_now(web: &UIView, script: &str) {
    unsafe {
        let _: () = msg_send![web, evaluateJavaScript: &*ns(script), completionHandler: std::ptr::null::<block2::DynBlock<dyn Fn(*mut AnyObject, *mut NSError)>>()];
    }
}

fn configure_web(id: u32, node: &Node) {
    let spec = node.widget.web();
    nc::register_web(id, spec.clone());
    WEBS.with(|w| {
        let mut w = w.borrow_mut();
        let Some(state) = w.get_mut(&id) else {
            return;
        };
        state.javascript = spec.javascript;
        if state.bridge != spec.bridge.as_ref() {
            let controller = content_controller(&state.view);
            unsafe {
                if !state.bridge.is_empty() {
                    let _: () = msg_send![&controller, removeScriptMessageHandlerForName: &*ns(&state.bridge)];
                }
                let _: () = msg_send![&controller, removeAllUserScripts];
                if !spec.bridge.is_empty() {
                    let _: () = msg_send![&controller, addScriptMessageHandler: &*state.delegate, name: &*ns(&spec.bridge)];
                    let source = nc::webkit_bridge_script(&spec.bridge);
                    if let Some(script_class) = class(c"WKUserScript") {
                        let allocated: Allocated<AnyObject> = msg_send![script_class, alloc];
                        let script: Retained<AnyObject> = msg_send![allocated, initWithSource: &*ns(&source), injectionTime: 0isize, forMainFrameOnly: true];
                        let _: () = msg_send![&controller, addUserScript: &*script];
                    }
                    // Also install into the page that is already loaded.
                    evaluate_now(&state.view, &source);
                }
            }
            state.bridge = spec.bridge.to_string();
        }
        if state.revision == Some(spec.revision) {
            return;
        }
        let first = state.revision.is_none();
        state.revision = Some(spec.revision);
        let web = &state.view;
        match spec.source {
            nc::SOURCE_URL => load_url(id, web, &spec.content),
            nc::SOURCE_HTML => {
                let base = (!spec.base_url.is_empty())
                    .then(|| {
                        approve_load(id, &spec.base_url);
                        ns_url(&spec.base_url)
                    })
                    .flatten();
                unsafe {
                    let _: *mut AnyObject = msg_send![web, loadHTMLString: &*ns(&spec.content), baseURL: base.as_deref().map_or(std::ptr::null(), |b| b as *const AnyObject)];
                }
            }
            _ if !first => unsafe {
                let _: *mut AnyObject = msg_send![web, loadHTMLString: &*ns(""), baseURL: std::ptr::null::<AnyObject>()];
            },
            _ => (),
        }
    });
}

/// Releases WebKit observers and handlers of a removed node.
pub(super) fn remove(id: u32) {
    let Some(state) = WEBS.with(|w| w.borrow_mut().remove(&id)) else {
        return;
    };
    nc::unregister_web(id);
    unsafe {
        let _: () =
            msg_send![&state.view, removeObserver: &*state.delegate, forKeyPath: &*ns("URL")];
        let _: () = msg_send![&state.view, stopLoading];
        let _: () = msg_send![&state.view, setNavigationDelegate: std::ptr::null::<AnyObject>()];
        if !state.bridge.is_empty() {
            let controller = content_controller(&state.view);
            let _: () =
                msg_send![&controller, removeScriptMessageHandlerForName: &*ns(&state.bridge)];
        }
    }
}

fn evaluate(id: u32, request: u32, script: &str) {
    let web = WEBS.with(|w| w.borrow().get(&id).map(|state| state.view.clone()));
    let Some(web) = web else {
        nc::emit_script(id, request, false, "web view not found");
        return;
    };
    let completion = RcBlock::new(move |result: *mut AnyObject, error: *mut NSError| {
        if let Some(error) = unsafe { error.as_ref() } {
            let mut message = error.localizedDescription().to_string();
            if let Some(detail) = error
                .userInfo()
                .objectForKey(&ns("WKJavaScriptExceptionMessage"))
                .and_then(|value| value.downcast::<NSString>().ok())
            {
                message = format!("{message}: {detail}");
            }
            nc::emit_script(id, request, false, &message);
            return;
        }
        let text = unsafe { result.as_ref() }
            .filter(|value| unsafe { msg_send![*value, isKindOfClass: NSString::class()] })
            .map(|value| unsafe { &*(value as *const AnyObject as *const NSString) }.to_string())
            .unwrap_or_else(|| "null".into());
        nc::emit_script(id, request, true, &text);
    });
    unsafe {
        let _: () = msg_send![&web, evaluateJavaScript: &*ns(&nc::json_script(script)), completionHandler: &*completion];
    }
}

fn web_command(id: u32, command: u8, argument: &str) {
    let web = WEBS.with(|w| w.borrow().get(&id).map(|state| state.view.clone()));
    let Some(web) = web else { return };
    unsafe {
        match command {
            nc::WEB_BACK => {
                let _: *mut AnyObject = msg_send![&web, goBack];
            }
            nc::WEB_FORWARD => {
                let _: *mut AnyObject = msg_send![&web, goForward];
            }
            nc::WEB_RELOAD => {
                let _: *mut AnyObject = msg_send![&web, reload];
            }
            nc::WEB_STOP => {
                let _: () = msg_send![&web, stopLoading];
            }
            nc::WEB_LOAD_APPROVED => load_url(id, &web, argument),
            _ => (),
        }
    }
}

// --------------------------------------------------------------- Dialogs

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

type OpenDialog = (Retained<UIAlertController>, Retained<DialogDelegate>);
thread_local! {
    static DIALOGS: RefCell<HashMap<u32, OpenDialog>> = RefCell::new(HashMap::new());
}

fn finish_dialog(request: u32, index: f32, text: &str) {
    let open = DIALOGS.with(|d| d.borrow_mut().remove(&request).is_some());
    if open {
        nc::emit_dialog(request, index, text);
    }
}

fn top_controller(host: &UIView) -> Option<Retained<UIViewController>> {
    let mut top = host.window()?.rootViewController()?;
    while let Some(next) = top.presentedViewController() {
        if next.isBeingDismissed() {
            break;
        }
        top = next;
    }
    Some(top)
}

fn show_dialog(dialog: Dialog, host: &UIView, anchor: Option<Retained<UIView>>) {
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
        let delegate: Retained<DialogDelegate> = unsafe { msg_send![super(allocated), init] };
        delegate
    };
    if sheet {
        if let Some(controller) = alert.presentationController() {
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

fn dismiss_dialog(request: u32) {
    let Some((alert, _)) = DIALOGS.with(|d| d.borrow_mut().remove(&request)) else {
        return;
    };
    if alert.presentingViewController().is_some() {
        alert.dismissViewControllerAnimated_completion(true, None);
    }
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
