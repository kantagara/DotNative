use super::*;

pub(super) fn url_string(url: Option<Retained<NSURL>>) -> String {
    url.and_then(|url| url.absoluteString())
        .map(|s| s.to_string())
        .unwrap_or_default()
}
define_class!(
    #[unsafe(super(NSObject))]
    #[thread_kind = MainThreadOnly]
    #[name = "DotNativeMacWebDelegate"]
    #[ivars = u32]
    pub(super) struct WebDelegate;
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
    pub(super) fn make(id: u32, mtm: MainThreadMarker) -> Retained<Self> {
        let allocated = Self::alloc(mtm).set_ivars(id);
        unsafe { msg_send![super(allocated), init] }
    }
}
pub(super) fn report_failure(id: u32, web: &WKWebView, error: &NSError) {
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
pub(super) struct WebState {
    pub(super) view: Retained<WKWebView>,
    pub(super) delegate: Retained<WebDelegate>,
    pub(super) revision: Option<u32>,
    pub(super) bridge: String,
}
thread_local! {
    pub(super) static WEBS: RefCell<HashMap<u32, WebState>> = RefCell::new(HashMap::new());
    pub(super) static DIALOGS: RefCell<HashMap<u32, Retained<AnyObject>>> = RefCell::new(HashMap::new());
}
pub(super) fn make_web(id: u32, mtm: MainThreadMarker) -> Retained<NSView> {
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
pub(super) fn detach(state: WebState) {
    unsafe {
        let _: () = msg_send![&*state.view, removeObserver: &*state.delegate, forKeyPath: &*NSString::from_str("URL")];
        state.view.setNavigationDelegate(None);
        state.view.stopLoading();
        let controller = state.view.configuration().userContentController();
        controller.removeAllScriptMessageHandlers();
        controller.removeAllUserScripts();
    }
}
pub(super) fn configure_web(id: u32, node: &Node) {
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
pub(super) fn load(id: u32, view: &WKWebView, url: &str) {
    let Some(target) = NSURL::URLWithString(&NSString::from_str(url)) else {
        return;
    };
    nc::approve_once(id, url);
    unsafe {
        view.loadRequest(&NSURLRequest::requestWithURL(&target));
    }
}
pub(super) fn web_view(id: u32) -> Option<Retained<WKWebView>> {
    WEBS.with(|w| w.borrow().get(&id).map(|state| state.view.clone()))
}
