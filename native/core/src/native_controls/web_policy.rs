//! WebView state, navigation allow-list and the presented-policy registry.
use super::EVENT_WEB_BLOCKED;
use std::{
    cell::RefCell,
    collections::{HashMap, HashSet},
    sync::Arc,
};

pub const SOURCE_NONE: u8 = 0;
pub const SOURCE_URL: u8 = 1;
pub const SOURCE_HTML: u8 = 2;

#[derive(Clone, Debug, PartialEq)]
pub struct WebSpec {
    /// Incremented by the managed writer for every new source request.
    pub revision: u32,
    pub source: u8,
    pub content: Arc<str>,
    pub base_url: Arc<str>,
    pub restrict: bool,
    pub javascript: bool,
    pub hosts: Arc<[Arc<str>]>,
    /// JavaScript global name of the message bridge; empty disables it.
    pub bridge: Arc<str>,
}
impl Default for WebSpec {
    fn default() -> Self {
        Self {
            revision: 0,
            source: SOURCE_NONE,
            content: Arc::from(""),
            base_url: Arc::from(""),
            restrict: false,
            javascript: true,
            hosts: Arc::from([]),
            bridge: Arc::from(""),
        }
    }
}

/// Lowercased host of an absolute hierarchical URL (`scheme://host[:port]/…`).
///
/// Returns `None` for URLs that WHATWG parsers and this simple splitter could
/// read differently: any backslash, ASCII control character or whitespace
/// anywhere in the URL, and userinfo (an `@` in the authority). Such URLs never
/// match an allow-list.
pub fn host(url: &str) -> Option<String> {
    if url
        .chars()
        .any(|c| c == '\\' || c.is_ascii_control() || c.is_whitespace())
    {
        return None;
    }
    let (_, rest) = url.split_once("://")?;
    let authority = rest.split(['/', '?', '#']).next()?;
    if authority.contains('@') {
        return None;
    }
    let host = if let Some(stripped) = authority.strip_prefix('[') {
        stripped.split_once(']')?.0
    } else {
        authority.split(':').next()?
    };
    (!host.is_empty()).then(|| host.trim_end_matches('.').to_ascii_lowercase())
}

fn scheme(url: &str) -> String {
    url.split(':').next().unwrap_or("").to_ascii_lowercase()
}

/// Whether `url` may be navigated to. Unrestricted views allow everything.
/// Restricted views always allow `about:` and `data:` documents; `http(s)` URLs
/// must have a host (see [`host`]: backslashes, control characters, whitespace
/// and userinfo make it `None`, which is denied) that matches the allow-list.
pub fn policy_allows(spec: &WebSpec, url: &str) -> bool {
    if !spec.restrict {
        return true;
    }
    match scheme(url).as_str() {
        "about" | "data" => return true,
        "http" | "https" => (),
        _ => return false,
    }
    let Some(host) = host(url) else {
        return false;
    };
    spec.hosts
        .iter()
        .any(|pattern| match pattern.strip_prefix("*.") {
            _ if pattern.as_ref() == "*" => true,
            Some(suffix) => host.len() > suffix.len() + 1 && host.ends_with(&format!(".{suffix}")),
            None => host == pattern.as_ref(),
        })
}

#[derive(Default)]
struct Policies {
    specs: HashMap<u32, Arc<WebSpec>>,
    approved: HashMap<u32, HashSet<String>>,
}
thread_local! { static POLICIES: RefCell<Policies> = RefCell::new(Policies::default()); }

/// Records the presented policy of a web view; adapters call this during sync.
pub fn register_web(id: u32, spec: Arc<WebSpec>) {
    POLICIES.with(|p| {
        p.borrow_mut().specs.insert(id, spec);
    });
}
/// Forgets a removed web view.
pub fn unregister_web(id: u32) {
    POLICIES.with(|p| {
        let mut p = p.borrow_mut();
        p.specs.remove(&id);
        p.approved.remove(&id);
    });
}
/// Allows one navigation to exactly `url` regardless of the allow-list: app
/// source loads and URLs the managed policy callback approved.
pub fn approve_once(id: u32, url: &str) {
    POLICIES.with(|p| {
        let mut p = p.borrow_mut();
        let set = p.approved.entry(id).or_default();
        if set.len() < 16 {
            set.insert(url.to_owned());
        }
    });
}
/// Main-frame navigation decision. Denied requests are reported as
/// WebNavigationBlocked so the managed policy callback can approve them.
pub fn decide_navigation(id: u32, url: &str) -> bool {
    let allowed = POLICIES.with(|p| {
        let mut p = p.borrow_mut();
        if p.approved.get_mut(&id).is_some_and(|set| set.remove(url)) {
            return true;
        }
        p.specs.get(&id).is_none_or(|spec| policy_allows(spec, url))
    });
    if !allowed {
        crate::events::emit(id, EVENT_WEB_BLOCKED, 0., url.to_owned());
    }
    allowed
}
/// Whether a page currently at `url` may use the message bridge. Only
/// `http`/`https` pages with a well-formed host (see [`host`]) that satisfy the
/// view's allow-list qualify (unrestricted views allow any such page);
/// `data:` and `about:` documents never get the bridge, even though restricted
/// views may navigate to them.
pub fn bridge_allows(id: u32, url: &str) -> bool {
    if !matches!(scheme(url).as_str(), "http" | "https") || host(url).is_none() {
        return false;
    }
    POLICIES.with(|p| {
        p.borrow()
            .specs
            .get(&id)
            .is_some_and(|spec| !spec.bridge.is_empty() && policy_allows(spec, url))
    })
}
