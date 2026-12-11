use super::*;

#[test]
fn web_state_is_retained_and_validated() {
    let mut engine = mounted();
    engine
        .flush(
            &BatchBuilder::default()
                .source(4, 1, SOURCE_URL, "https://example.com/a")
                .policy(4, 1, &["example.com", "*.cdn.example.com"])
                .bridge(4, "host")
                .finish(),
        )
        .unwrap();
    let web = engine.node(4).unwrap().widget.web();
    assert_eq!(
        (web.revision, web.source, &*web.content),
        (1, SOURCE_URL, "https://example.com/a")
    );
    assert!(web.restrict && web.javascript);
    assert_eq!(&*web.bridge, "host");
    for bad in [
        BatchBuilder::default()
            .source(4, 2, SOURCE_URL, "javascript:alert(1)")
            .finish(),
        BatchBuilder::default()
            .source(4, 2, SOURCE_URL, "https://")
            .finish(),
        BatchBuilder::default().source(4, 2, 3, "").finish(),
        BatchBuilder::default()
            .source(4, 2, SOURCE_NONE, "x")
            .finish(),
        BatchBuilder::default().policy(4, 4, &[]).finish(),
        BatchBuilder::default()
            .policy(4, 1, &["Example.com"])
            .finish(),
        BatchBuilder::default().policy(4, 1, &["*.*.com"]).finish(),
        BatchBuilder::default().bridge(4, "1bad").finish(),
        BatchBuilder::default().bridge(4, "a.b").finish(),
        BatchBuilder::default()
            .source(2, 2, SOURCE_HTML, "<p>")
            .finish(),
        BatchBuilder::default().evaluate(2, 1, "1").finish(),
        BatchBuilder::default().evaluate(4, 0, "1").finish(),
        BatchBuilder::default().command(4, 5, "").finish(),
        BatchBuilder::default().command(4, WEB_BACK, "x").finish(),
        BatchBuilder::default()
            .command(4, WEB_LOAD_APPROVED, "ftp://x")
            .finish(),
    ] {
        assert!(engine.flush(&bad).is_err());
        assert_eq!(engine.node(4).unwrap().widget.web(), web);
        assert!(engine.take_actions().is_empty());
    }
    engine
        .flush(
            &BatchBuilder::default()
                .source(4, 2, SOURCE_HTML, "<p>hi</p>")
                .policy(4, 2, &[])
                .finish(),
        )
        .unwrap();
    let web = engine.node(4).unwrap().widget.web();
    assert_eq!(
        (web.source, web.restrict, web.javascript),
        (SOURCE_HTML, false, false)
    );
    assert_eq!(&*web.bridge, "host");
}
#[test]
fn imperative_actions_queue_only_after_commit() {
    let mut engine = mounted();
    assert!(engine
        .flush(
            &BatchBuilder::default()
                .evaluate(4, 7, "document.title")
                .dialog(1, 0, 0, 0, &[(ROLE_DEFAULT, "OK")])
                .picker(3, 0, &["x"])
                .finish()
        )
        .is_err());
    assert!(engine.take_actions().is_empty());
    engine
        .flush(
            &BatchBuilder::default()
                .evaluate(4, 7, "document.title")
                .command(4, WEB_LOAD_APPROVED, "https://example.org/")
                .dialog(
                    9,
                    1,
                    0,
                    2,
                    &[(ROLE_DESTRUCTIVE, "Delete"), (ROLE_CANCEL, "Cancel")],
                )
                .dismiss(9)
                .finish(),
        )
        .unwrap();
    let actions = engine.take_actions();
    assert_eq!(actions.len(), 4);
    assert_eq!(
        actions[0],
        Action::Evaluate {
            id: 4,
            request: 7,
            script: "document.title".into()
        }
    );
    match &actions[2] {
        Action::ShowDialog(dialog) => {
            assert_eq!((dialog.request, dialog.style, dialog.anchor), (9, 1, 2));
            assert_eq!(dialog.cancel_index(), Some(1));
            assert_eq!(dialog.initial, "Ada");
        }
        other => panic!("{other:?}"),
    }
    assert_eq!(actions[3], Action::DismissDialog(9));
    assert!(engine.take_actions().is_empty());
    // The web view node itself is not marked changed by imperative commands.
    let revision = engine.node(4).unwrap().revision;
    engine
        .flush(&BatchBuilder::default().evaluate(4, 8, "1").finish())
        .unwrap();
    assert_eq!(engine.node(4).unwrap().revision, revision);
    engine.take_actions();
}
#[test]
fn navigation_policy_matches_hosts() {
    let spec = WebSpec {
        restrict: true,
        hosts: Arc::from([Arc::from("example.com"), Arc::from("*.cdn.test")]),
        ..WebSpec::default()
    };
    assert!(policy_allows(&spec, "https://example.com/path?q"));
    assert!(policy_allows(&spec, "https://EXAMPLE.com:8443/"));
    assert!(!policy_allows(&spec, "https://user@EXAMPLE.com:8443/"));
    assert!(!policy_allows(&spec, "https://evil.com/?example.com"));
    assert!(!policy_allows(&spec, "https://example.com.evil.com/"));
    assert!(policy_allows(&spec, "https://a.cdn.test/x"));
    assert!(!policy_allows(&spec, "https://cdn.test/x"));
    assert!(!policy_allows(&spec, "https://acdn.test/x"));
    assert!(policy_allows(&spec, "about:blank"));
    assert!(!policy_allows(&spec, "mailto:a@example.com"));
    assert!(!policy_allows(&spec, "file:///etc/passwd"));
    assert!(policy_allows(&WebSpec::default(), "file:///x"));

    crate::events::retain_bindings(|_| false);
    while crate::events::take_for_test().is_some() {}
    register_web(77, Arc::new(spec));
    assert!(!decide_navigation(77, "https://other.test/"));
    assert_eq!(
        crate::events::take_for_test(),
        Some((77, EVENT_WEB_BLOCKED, 0., "https://other.test/".into()))
    );
    approve_once(77, "https://other.test/");
    assert!(decide_navigation(77, "https://other.test/"));
    assert!(!decide_navigation(77, "https://other.test/"));
    while crate::events::take_for_test().is_some() {}
    assert!(!bridge_allows(77, "https://example.com/"));
    unregister_web(77);
    assert!(decide_navigation(77, "https://other.test/"));
}
#[test]
fn hostile_urls_have_no_host_and_are_denied() {
    let spec = WebSpec {
        restrict: true,
        hosts: Arc::from([Arc::from("ok.example")]),
        bridge: Arc::from("app"),
        ..WebSpec::default()
    };
    for url in [
        "https://evil.example\\@ok.example/",
        "https://ok.example@evil.example/",
        "https://ok.example#@evil.example",
        "https://ok.example\t.evil.example/",
        "https://ok.example\n.evil.example/",
        "https://ok.example\\.evil.example/",
        "https://ok.example /",
        "https://ok.example\u{1}/",
    ] {
        let allowed = url == "https://ok.example#@evil.example";
        assert_eq!(host(url).is_some(), allowed, "{url:?}");
        assert_eq!(policy_allows(&spec, url), allowed, "{url:?}");
    }
    assert_eq!(
        host("https://ok.example#@evil.example").as_deref(),
        Some("ok.example")
    );
    assert_eq!(host("https://[::1]:8080/x").as_deref(), Some("::1"));
    assert_eq!(host("https://OK.Example./x").as_deref(), Some("ok.example"));
    assert!(policy_allows(&spec, "HTTPS://OK.EXAMPLE./x"));
    assert!(policy_allows(&spec, "data:text/html,<p>hi there</p>"));
    assert!(policy_allows(&spec, "about:blank"));

    register_web(78, Arc::new(spec));
    assert!(bridge_allows(78, "https://ok.example/"));
    assert!(bridge_allows(78, "HTTPS://ok.example./x"));
    assert!(!bridge_allows(78, "https://evil.example\\@ok.example/"));
    assert!(!bridge_allows(78, "https://ok.example@evil.example/"));
    assert!(!bridge_allows(78, "data:text/html,<p>x</p>"));
    assert!(!bridge_allows(78, "about:blank"));
    assert!(!bridge_allows(78, "https://evil.example/"));
    assert!(decide_navigation(78, "data:text/html,<p>x</p>"));
    assert!(decide_navigation(78, "about:blank"));
    assert!(!decide_navigation(78, "https://evil.example\\@ok.example/"));
    crate::events::retain_bindings(|_| false);
    while crate::events::take_for_test().is_some() {}
    unregister_web(78);

    let open = WebSpec {
        bridge: Arc::from("app"),
        ..WebSpec::default()
    };
    register_web(79, Arc::new(open));
    assert!(bridge_allows(79, "https://anything.example/"));
    assert!(!bridge_allows(79, "data:text/html,x"));
    assert!(!bridge_allows(79, "about:blank"));
    unregister_web(79);
}
#[test]
fn javascript_helpers_escape_text() {
    assert_eq!(
        js_string("a\"b\\c\n\u{2028}\u{1}"),
        "\"a\\\"b\\\\c\\n\\u2028\\u0001\""
    );
    assert!(json_script("1+1").contains("(0,eval)(\"1+1\")"));
    assert!(webkit_bridge_script("host").contains("messageHandlers[\"host\"]"));
}
