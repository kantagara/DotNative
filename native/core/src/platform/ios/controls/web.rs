//! WKWebView host reached through the Objective-C runtime: navigation
//! delegate, script bridge, commands and teardown.
//! All calls below require the main thread, proven by `MainThreadMarker`.
use super::*;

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
            // SAFETY: `preferences` is the live WKWebpagePreferences WebKit passed to this
            //         callback; `setAllowsContentJavaScript:` takes one BOOL.
            unsafe {
                let _: () = msg_send![preferences, setAllowsContentJavaScript: javascript];
            }
            // SAFETY: `action` is the live WKNavigationAction WebKit passed to this callback;
            //         `targetFrame` is a plain getter that may return nil, which the next line
            //         checks.
            let target: *mut AnyObject = unsafe { msg_send![action, targetFrame] };
            // SAFETY: `target` was checked non-null just above (short-circuit) and is a live
            //         WKFrameInfo; `isMainFrame` returns BOOL.
            let main = target.is_null() || unsafe { msg_send![target, isMainFrame] };
            // SAFETY: `action` is the live WKNavigationAction WebKit passed to this callback;
            //         `request` is a plain getter returning a live NSURLRequest.
            let request: *mut AnyObject = unsafe { msg_send![action, request] };
            // SAFETY: `request` is the NSURLRequest owned by `action`; `URL` is a plain getter
            //         returning an optional NSURL (messaging nil is defined), and `url_string`
            //         accepts null.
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
                // SAFETY: `web` is the live WKWebView WebKit passed to this callback and `request`
                //         the live request owned by `action`; `loadRequest:` takes one NSURLRequest
                //         and the returned navigation is ignored.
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
            // SAFETY: `message` is the live WKScriptMessage WebKit passed to this callback;
            //         `frameInfo` is a plain getter that may return nil, which the next line
            //         checks.
            let frame: *mut AnyObject = unsafe { msg_send![message, frameInfo] };
            // SAFETY: `frame` was checked non-null just above (short-circuit) and is a live
            //         WKFrameInfo; `isMainFrame` returns BOOL.
            if frame.is_null() || !unsafe { msg_send![frame, isMainFrame] } {
                return;
            }
            // SAFETY: `message` is the live WKScriptMessage WebKit passed to this callback;
            //         `webView` is a plain getter that may return nil, which is handled below.
            let web: *mut AnyObject = unsafe { msg_send![message, webView] };
            // SAFETY: WebKit passes nil or a live WKWebView that outlives this callback.
            let Some(web) = (unsafe { web.as_ref() }) else { return };
            if !nc::bridge_allows(id, &web_url(web)) {
                return;
            }
            // SAFETY: `message` is the live WKScriptMessage WebKit passed to this callback; `body`
            //         is a plain getter that may return nil, which is handled below.
            let body: *mut AnyObject = unsafe { msg_send![message, body] };
            // SAFETY: WKScriptMessage.body is nil or a live object for this callback.
            let Some(body) = (unsafe { body.as_ref() }) else { return };
            // SAFETY: `body` is a live object (checked non-null above) and `isKindOfClass:` takes
            //         one Class and returns BOOL.
            let is_string: bool = unsafe { msg_send![body, isKindOfClass: NSString::class()] };
            if is_string {
                // SAFETY: isKindOfClass: NSString was checked just above, so the cast is valid.
                let text: &NSString = unsafe { &*(body as *const AnyObject as *const NSString) };
                nc::emit_message(id, &text.to_string());
            }
        }
    }
);
impl WebDelegate {
    fn new(id: u32, mtm: MainThreadMarker) -> Retained<Self> {
        let allocated = Self::alloc(mtm).set_ivars(WebIvars { id });
        // SAFETY: `allocated` comes from `alloc` with the ivars set on the main thread (`mtm`), so
        //         `init` is the valid next step and returns the initialised delegate.
        let delegate: Retained<Self> = unsafe { msg_send![super(allocated), init] };
        declare_protocols();
        delegate
    }
}

/// WebKit dispatches by selector; declare conformance as well for APIs that check it.
pub(super) fn declare_protocols() {
    thread_local! { static DONE: Cell<bool> = const { Cell::new(false) }; }
    if DONE.with(|done| done.replace(true)) {
        return;
    }
    let class = WebDelegate::class() as *const AnyClass as *mut AnyClass;
    for name in [c"WKNavigationDelegate", c"WKScriptMessageHandler"] {
        if let Some(protocol) = AnyProtocol::get(name) {
            // SAFETY: `class` is the registered WebDelegate class and `protocol` a live
            // protocol; `DONE` guards against adding it twice.
            unsafe { objc2::ffi::class_addProtocol(class, protocol) };
        }
    }
}

pub(super) fn report_failure(id: u32, web: &AnyObject, error: &NSError) {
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
/// # Safety
/// `url` must be null or point to a live NSURL for the duration of the call.
unsafe fn url_string(url: *mut AnyObject) -> String {
    // SAFETY: guaranteed by this function's contract.
    let Some(url) = (unsafe { url.as_ref() }) else {
        return String::new();
    };
    // SAFETY: `url` is a live NSURL (null is handled above) and `absoluteString` takes no arguments
    //         and returns an optional NSString.
    let text: Option<Retained<NSString>> = unsafe { msg_send![url, absoluteString] };
    text.map(|t| t.to_string()).unwrap_or_default()
}
pub(super) fn web_url(web: &AnyObject) -> String {
    // SAFETY: `web` is a live WKWebView and `URL` is a plain getter returning an optional NSURL;
    //         `url_string` accepts null.
    unsafe { url_string(msg_send![web, URL]) }
}
pub(super) fn ns_url(value: &str) -> Option<Retained<AnyObject>> {
    // SAFETY: `URLWithString:` is an NSURL class method taking one live NSString and returning an
    //         optional retained NSURL.
    unsafe { msg_send![AnyClass::get(c"NSURL")?, URLWithString: &*ns(value)] }
}

pub(super) struct WebState {
    view: Retained<UIView>,
    delegate: Retained<WebDelegate>,
    revision: Option<u32>,
    bridge: String,
    javascript: bool,
}
thread_local! { static WEBS: RefCell<HashMap<u32, WebState>> = RefCell::new(HashMap::new()); }

pub(super) fn class(name: &CStr) -> Option<&'static AnyClass> {
    AnyClass::get(name)
}

pub(super) fn create_web(id: u32, mtm: MainThreadMarker) -> Retained<UIView> {
    let (Some(web_class), Some(config_class)) =
        (class(c"WKWebView"), class(c"WKWebViewConfiguration"))
    else {
        super::sf_symbols::warn_once("ios:webkit", || {
            "WebKit.framework is not linked; WebView renders empty".into()
        });
        return UIView::initWithFrame(UIView::alloc(mtm), CGRect::ZERO);
    };
    let delegate = WebDelegate::new(id, mtm);
    // SAFETY: `config_class` and `web_class` are WKWebViewConfiguration and WKWebView, looked up by
    //         name and checked above; `new` and `initWithFrame:configuration:` are their designated
    //         initialisers. The delegate is retained in `WebState`, which outlives the unretained
    //         navigation delegate and the key-value observer (both removed in `detach`).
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

pub(super) fn content_controller(web: &UIView) -> Retained<AnyObject> {
    // SAFETY: `web` is a live WKWebView; `configuration` and `userContentController` are plain
    //         getters returning retained objects.
    unsafe {
        let config: Retained<AnyObject> = msg_send![web, configuration];
        msg_send![&config, userContentController]
    }
}

/// Approves the URL as written plus the forms WebKit may normalize it to.
pub(super) fn approve_load(id: u32, url: &str) {
    nc::approve_once(id, url);
    if let Some(normalized) =
        // SAFETY: `u` is a retained NSURL that lives through the closure.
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

pub(super) fn load_url(id: u32, web: &UIView, url: &str) {
    approve_load(id, url);
    let (Some(url), Some(request_class)) = (ns_url(url), class(c"NSURLRequest")) else {
        return;
    };
    // SAFETY: `web` is a live WKWebView and `request` a retained NSURLRequest built from a
    //         validated NSURL; `loadRequest:` takes one NSURLRequest and the navigation result is
    //         ignored.
    unsafe {
        let request: Retained<AnyObject> = msg_send![request_class, requestWithURL: &*url];
        let _: *mut AnyObject = msg_send![web, loadRequest: &*request];
    }
}

pub(super) fn evaluate_now(web: &UIView, script: &str) {
    // SAFETY: `web` is a live WKWebView; `evaluateJavaScript:completionHandler:` takes a live
    //         NSString and a nullable block, and null is passed.
    unsafe {
        let _: () = msg_send![web, evaluateJavaScript: &*ns(script), completionHandler: std::ptr::null::<block2::DynBlock<dyn Fn(*mut AnyObject, *mut NSError)>>()];
    }
}

pub(super) fn configure_web(id: u32, node: &Node) {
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
            // SAFETY: `controller` is the live WKUserContentController; the handler is the delegate
            //         retained by `state` (the controller retains it too and `detach` removes it),
            //         and every NSString argument lives for its call.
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
                // SAFETY: `web` is a live WKWebView; `loadHTMLString:baseURL:` takes a live
                //         NSString and a nullable NSURL that lives for the call.
                unsafe {
                    let _: *mut AnyObject = msg_send![web, loadHTMLString: &*ns(&spec.content), baseURL: base.as_deref().map_or(std::ptr::null(), |b| b as *const AnyObject)];
                }
            }
            // SAFETY: `web` is a live WKWebView; `loadHTMLString:baseURL:` takes a live NSString
            //         and a null base URL.
            _ if !first => unsafe {
                let _: *mut AnyObject = msg_send![web, loadHTMLString: &*ns(""), baseURL: std::ptr::null::<AnyObject>()];
            },
            _ => (),
        }
    });
}

/// Releases WebKit observers and handlers of a removed node.
pub(in crate::platform::ios) fn remove(id: u32) {
    let Some(state) = WEBS.with(|w| w.borrow_mut().remove(&id)) else {
        return;
    };
    nc::unregister_web(id);
    // SAFETY: `state.view` and `state.delegate` are the live objects registered in `make_web`; the
    //         observer is removed with the key path it was added with, and the navigation delegate
    //         is cleared with nil, before either object can be released.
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

pub(super) fn evaluate(id: u32, request: u32, script: &str) {
    let web = WEBS.with(|w| w.borrow().get(&id).map(|state| state.view.clone()));
    let Some(web) = web else {
        nc::emit_script(id, request, false, "web view not found");
        return;
    };
    let completion = RcBlock::new(move |result: *mut AnyObject, error: *mut NSError| {
        // SAFETY: WebKit passes nil or a live NSError for the duration of the completion block.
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
        // SAFETY: `result` is nil or a live object during the completion block; the
        // NSString cast is guarded by the isKindOfClass: filter.
        let text = unsafe { result.as_ref() }
            .filter(|value| unsafe { msg_send![*value, isKindOfClass: NSString::class()] })
            .map(|value| unsafe { &*(value as *const AnyObject as *const NSString) }.to_string())
            .unwrap_or_else(|| "null".into());
        nc::emit_script(id, request, true, &text);
    });
    // SAFETY: `web` is a live WKWebView and `completion` a live block retained by WebKit until it
    //         fires; `evaluateJavaScript:completionHandler:` takes a live NSString and that block.
    unsafe {
        let _: () = msg_send![&web, evaluateJavaScript: &*ns(&nc::json_script(script)), completionHandler: &*completion];
    }
}

pub(super) fn web_command(id: u32, command: u8, argument: &str) {
    let web = WEBS.with(|w| w.borrow().get(&id).map(|state| state.view.clone()));
    let Some(web) = web else { return };
    // SAFETY: `web` is a live WKWebView and every selector used here takes no arguments (`goBack`,
    //         `goForward`, `reload`, `stopLoading`) or one NSURLRequest that lives for the call.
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
