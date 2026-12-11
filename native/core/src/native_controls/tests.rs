use super::*;
use crate::Kind;

#[derive(Default)]
struct Batch {
    payload: Vec<u8>,
    count: u32,
}
fn s(out: &mut Vec<u8>, value: &str) {
    out.extend((value.len() as u32).to_le_bytes());
    out.extend(value.as_bytes());
}
impl Batch {
    fn op(&mut self, op: u8, p: &[u8]) -> &mut Self {
        self.payload.push(op);
        self.payload.extend((p.len() as u32).to_le_bytes());
        self.payload.extend(p);
        self.count += 1;
        self
    }
    fn create(&mut self, id: u32, kind: u8) -> &mut Self {
        let mut p = id.to_le_bytes().to_vec();
        p.push(kind);
        self.op(1, &p)
    }
    fn root(&mut self, id: u32) -> &mut Self {
        self.op(5, &id.to_le_bytes())
    }
    fn viewport(&mut self) -> &mut Self {
        let mut p = 320f32.to_le_bytes().to_vec();
        p.extend(480f32.to_le_bytes());
        self.op(7, &p)
    }
    fn children(&mut self, id: u32, children: &[u32]) -> &mut Self {
        let mut p = id.to_le_bytes().to_vec();
        p.extend((children.len() as u32).to_le_bytes());
        for child in children {
            p.extend(child.to_le_bytes());
        }
        self.op(4, &p)
    }
    fn picker(&mut self, id: u32, selected: i32, items: &[&str]) -> &mut Self {
        let mut p = id.to_le_bytes().to_vec();
        p.extend(selected.to_le_bytes());
        p.push(0);
        p.extend((items.len() as u32).to_le_bytes());
        s(&mut p, "Choose");
        for item in items {
            s(&mut p, item);
        }
        self.op(OP_PICKER, &p)
    }
    fn date(
        &mut self,
        id: u32,
        mode: u8,
        value: i64,
        min: Option<i64>,
        max: Option<i64>,
    ) -> &mut Self {
        let mut p = id.to_le_bytes().to_vec();
        p.extend([mode, 0, min.is_some() as u8 | (max.is_some() as u8) << 1]);
        p.extend(value.to_le_bytes());
        p.extend(min.unwrap_or(0).to_le_bytes());
        p.extend(max.unwrap_or(0).to_le_bytes());
        self.op(OP_DATE_PICKER, &p)
    }
    fn source(&mut self, id: u32, revision: u32, kind: u8, content: &str) -> &mut Self {
        let mut p = id.to_le_bytes().to_vec();
        p.extend(revision.to_le_bytes());
        p.push(kind);
        s(&mut p, content);
        s(&mut p, "");
        self.op(OP_WEB_SOURCE, &p)
    }
    fn policy(&mut self, id: u32, flags: u8, hosts: &[&str]) -> &mut Self {
        let mut p = id.to_le_bytes().to_vec();
        p.push(flags);
        p.extend((hosts.len() as u32).to_le_bytes());
        for host in hosts {
            s(&mut p, host);
        }
        self.op(OP_WEB_POLICY, &p)
    }
    fn evaluate(&mut self, id: u32, request: u32, script: &str) -> &mut Self {
        let mut p = id.to_le_bytes().to_vec();
        p.extend(request.to_le_bytes());
        s(&mut p, script);
        self.op(OP_WEB_EVALUATE, &p)
    }
    fn bridge(&mut self, id: u32, name: &str) -> &mut Self {
        let mut p = id.to_le_bytes().to_vec();
        s(&mut p, name);
        self.op(OP_WEB_BRIDGE, &p)
    }
    fn dialog(
        &mut self,
        request: u32,
        style: u8,
        flags: u8,
        anchor: u32,
        buttons: &[(u8, &str)],
    ) -> &mut Self {
        let mut p = request.to_le_bytes().to_vec();
        p.extend([style, flags]);
        p.extend(anchor.to_le_bytes());
        for text in ["Title", "Message", "Name", "Ada"] {
            s(&mut p, text);
        }
        p.extend((buttons.len() as u32).to_le_bytes());
        for (role, label) in buttons {
            p.push(*role);
            s(&mut p, label);
        }
        self.op(OP_SHOW_DIALOG, &p)
    }
    fn dismiss(&mut self, request: u32) -> &mut Self {
        self.op(OP_DISMISS_DIALOG, &request.to_le_bytes())
    }
    fn command(&mut self, id: u32, command: u8, argument: &str) -> &mut Self {
        let mut p = id.to_le_bytes().to_vec();
        p.push(command);
        s(&mut p, argument);
        self.op(OP_WEB_COMMAND, &p)
    }
    fn bytes(&self) -> Vec<u8> {
        let mut b = b"DNTV".to_vec();
        b.extend(crate::protocol::PROTOCOL_VERSION.to_le_bytes());
        b.extend(16u16.to_le_bytes());
        b.extend(((16 + self.payload.len()) as u32).to_le_bytes());
        b.extend(self.count.to_le_bytes());
        b.extend(&self.payload);
        b
    }
}

fn mounted() -> crate::Engine {
    let mut engine = crate::tests::engine();
    engine
        .flush(
            &Batch::default()
                .viewport()
                .create(1, 1)
                .create(2, 18)
                .create(3, 19)
                .create(4, 20)
                .children(1, &[2, 3, 4])
                .root(1)
                .bytes(),
        )
        .unwrap();
    engine
}

const DAY: i64 = TICKS_PER_DAY;
const JAN_2024: i64 = 638_396_640_000_000_000;

#[test]
fn new_kinds_round_trip_wire_ids() {
    assert_eq!(Kind::Picker.wire_id(), 18);
    assert_eq!(Kind::DatePicker.wire_id(), 19);
    assert_eq!(Kind::WebView.wire_id(), 20);
    let engine = mounted();
    assert_eq!(engine.node(2).unwrap().kind, Kind::Picker);
    assert_eq!(engine.node(4).unwrap().kind, Kind::WebView);
    assert!(!Kind::WebView.is_container());
}

#[test]
fn picker_options_are_stored_and_validated_transactionally() {
    let mut engine = mounted();
    engine
        .flush(&Batch::default().picker(2, 1, &["Red", "Green"]).bytes())
        .unwrap();
    let spec = engine.node(2).unwrap().widget.picker().unwrap().clone();
    assert_eq!(spec.selected, 1);
    assert_eq!(&*spec.items[1], "Green");
    assert_eq!(&*spec.placeholder, "Choose");
    for bad in [
        Batch::default().picker(2, 2, &["Red", "Green"]).bytes(),
        Batch::default().picker(2, -2, &["Red"]).bytes(),
        // Wrong kind, after a valid change in the same batch.
        Batch::default()
            .picker(2, 0, &["Blue"])
            .picker(3, 0, &["Blue"])
            .bytes(),
    ] {
        assert!(engine.flush(&bad).is_err());
        assert_eq!(engine.node(2).unwrap().widget.picker().unwrap(), &spec);
    }
    let mut truncated = Batch::default().picker(2, 0, &["Red"]).bytes();
    truncated.truncate(truncated.len() - 1);
    assert!(engine.flush(&truncated).is_err());
    // Empty option lists with no selection are legal.
    engine
        .flush(&Batch::default().picker(2, -1, &[]).bytes())
        .unwrap();
    assert!(engine
        .node(2)
        .unwrap()
        .widget
        .picker()
        .unwrap()
        .items
        .is_empty());
}

#[test]
fn date_values_are_range_checked() {
    let mut engine = mounted();
    engine
        .flush(
            &Batch::default()
                .date(
                    3,
                    DATE_MODE_DATE,
                    JAN_2024,
                    Some(JAN_2024 - DAY),
                    Some(JAN_2024 + DAY),
                )
                .bytes(),
        )
        .unwrap();
    let spec = engine.node(3).unwrap().widget.date();
    assert_eq!(
        (spec.value, spec.min, spec.max),
        (JAN_2024, Some(JAN_2024 - DAY), Some(JAN_2024 + DAY))
    );
    for bad in [
        Batch::default()
            .date(3, DATE_MODE_DATE, JAN_2024 + 1, None, None)
            .bytes(),
        Batch::default()
            .date(3, DATE_MODE_DATE, JAN_2024, Some(JAN_2024 + DAY), None)
            .bytes(),
        Batch::default()
            .date(3, DATE_MODE_TIME, 1440, None, None)
            .bytes(),
        Batch::default()
            .date(3, DATE_MODE_DATE_TIME, -1, None, None)
            .bytes(),
        Batch::default().date(3, 3, 0, None, None).bytes(),
        Batch::default()
            .date(3, DATE_MODE_TIME, 10, Some(20), Some(5))
            .bytes(),
        Batch::default()
            .date(2, DATE_MODE_TIME, 10, None, None)
            .bytes(),
    ] {
        assert!(engine.flush(&bad).is_err());
        assert_eq!(engine.node(3).unwrap().widget.date(), spec);
    }
    // Unused min/max slots must be zero.
    let mut dirty = Batch::default()
        .date(3, DATE_MODE_TIME, 10, None, None)
        .bytes();
    let len = dirty.len();
    dirty[len - 1] = 1;
    assert!(engine.flush(&dirty).is_err());
    engine
        .flush(
            &Batch::default()
                .date(3, DATE_MODE_TIME, 615, Some(0), Some(1439))
                .bytes(),
        )
        .unwrap();
    assert_eq!(engine.node(3).unwrap().widget.date().value, 615);
}

#[test]
fn date_conversion_normalizes_native_values() {
    let date = DateSpec {
        mode: DATE_MODE_DATE,
        value: JAN_2024,
        min: Some(JAN_2024),
        ..DateSpec::default()
    };
    let millis = date.unix_millis(JAN_2024);
    assert_eq!(millis, 1_704_067_200_000.);
    assert_eq!(date.from_unix_millis(millis + 3_600_000. * 13.), JAN_2024);
    assert_eq!(date.from_unix_millis(millis - 1.), JAN_2024);
    assert_eq!(date.from_unix_millis(millis + 86_400_000.), JAN_2024 + DAY);
    let time = DateSpec {
        mode: DATE_MODE_TIME,
        value: 0,
        ..DateSpec::default()
    };
    assert_eq!(time.from_unix_millis(615. * 60_000. + 59_000.), 615);
    assert_eq!(time.unix_millis(615), 615. * 60_000.);
    let instant = DateSpec {
        mode: DATE_MODE_DATE_TIME,
        ..DateSpec::default()
    };
    assert_eq!(instant.from_unix_millis(1.5), UNIX_EPOCH_TICKS + 10_000);
}

#[test]
fn web_state_is_retained_and_validated() {
    let mut engine = mounted();
    engine
        .flush(
            &Batch::default()
                .source(4, 1, SOURCE_URL, "https://example.com/a")
                .policy(4, 1, &["example.com", "*.cdn.example.com"])
                .bridge(4, "host")
                .bytes(),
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
        Batch::default()
            .source(4, 2, SOURCE_URL, "javascript:alert(1)")
            .bytes(),
        Batch::default()
            .source(4, 2, SOURCE_URL, "https://")
            .bytes(),
        Batch::default().source(4, 2, 3, "").bytes(),
        Batch::default().source(4, 2, SOURCE_NONE, "x").bytes(),
        Batch::default().policy(4, 4, &[]).bytes(),
        Batch::default().policy(4, 1, &["Example.com"]).bytes(),
        Batch::default().policy(4, 1, &["*.*.com"]).bytes(),
        Batch::default().bridge(4, "1bad").bytes(),
        Batch::default().bridge(4, "a.b").bytes(),
        Batch::default().source(2, 2, SOURCE_HTML, "<p>").bytes(),
        Batch::default().evaluate(2, 1, "1").bytes(),
        Batch::default().evaluate(4, 0, "1").bytes(),
        Batch::default().command(4, 5, "").bytes(),
        Batch::default().command(4, WEB_BACK, "x").bytes(),
        Batch::default()
            .command(4, WEB_LOAD_APPROVED, "ftp://x")
            .bytes(),
    ] {
        assert!(engine.flush(&bad).is_err());
        assert_eq!(engine.node(4).unwrap().widget.web(), web);
        assert!(engine.take_actions().is_empty());
    }
    engine
        .flush(
            &Batch::default()
                .source(4, 2, SOURCE_HTML, "<p>hi</p>")
                .policy(4, 2, &[])
                .bytes(),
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
            &Batch::default()
                .evaluate(4, 7, "document.title")
                .dialog(1, 0, 0, 0, &[(ROLE_DEFAULT, "OK")])
                .picker(3, 0, &["x"])
                .bytes()
        )
        .is_err());
    assert!(engine.take_actions().is_empty());
    engine
        .flush(
            &Batch::default()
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
                .bytes(),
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
        .flush(&Batch::default().evaluate(4, 8, "1").bytes())
        .unwrap();
    assert_eq!(engine.node(4).unwrap().revision, revision);
    engine.take_actions();
}

#[test]
fn dialogs_are_validated() {
    let mut engine = mounted();
    for bad in [
        Batch::default().dialog(0, 0, 0, 0, &[(0, "OK")]).bytes(),
        Batch::default().dialog(1, 2, 0, 0, &[(0, "OK")]).bytes(),
        Batch::default().dialog(1, 0, 2, 0, &[(0, "OK")]).bytes(),
        Batch::default().dialog(1, 1, 1, 0, &[(0, "OK")]).bytes(),
        Batch::default().dialog(1, 0, 0, 0, &[]).bytes(),
        Batch::default().dialog(1, 0, 0, 0, &[(3, "OK")]).bytes(),
        Batch::default().dialog(1, 0, 0, 0, &[(0, "  ")]).bytes(),
        Batch::default()
            .dialog(1, 0, 0, 0, &[(1, "A"), (1, "B")])
            .bytes(),
        Batch::default().dialog(1, 0, 0, 99, &[(0, "OK")]).bytes(),
        Batch::default().dialog(1, 0, 0, 0, &[(0, "OK"); 9]).bytes(),
        Batch::default().dismiss(0).bytes(),
    ] {
        assert!(engine.flush(&bad).is_err());
        assert!(engine.take_actions().is_empty());
    }
    engine
        .flush(
            &Batch::default()
                .dialog(1, 0, 3, 0, &[(0, "OK"), (1, "Cancel")])
                .bytes(),
        )
        .unwrap();
    match &engine.take_actions()[0] {
        Action::ShowDialog(d) => assert!(d.input && d.secure),
        other => panic!("{other:?}"),
    }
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
fn fallback_labels_describe_the_value() {
    let date = |mode, value| DateSpec {
        mode,
        value,
        ..DateSpec::default()
    };
    assert_eq!(date(DATE_MODE_DATE, JAN_2024).display_text(), "2024-01-01");
    assert_eq!(date(DATE_MODE_DATE, 0).display_text(), "0001-01-01");
    assert_eq!(
        date(DATE_MODE_DATE, MAX_TICKS - MAX_TICKS % DAY).display_text(),
        "9999-12-31"
    );
    assert_eq!(
        date(DATE_MODE_DATE, JAN_2024 + 59 * DAY).display_text(),
        "2024-02-29"
    );
    assert_eq!(date(DATE_MODE_TIME, 615).display_text(), "10:15");
    assert_eq!(
        date(
            DATE_MODE_DATE_TIME,
            JAN_2024 + 13 * 36_000_000_000 + 5 * 600_000_000
        )
        .display_text(),
        "2024-01-01 13:05 UTC"
    );
    let picker = PickerSpec {
        selected: -1,
        style: 0,
        placeholder: Arc::from("Pick"),
        items: Arc::from([Arc::from("A")]),
    };
    assert_eq!(&*picker.label(), "Pick");
    assert_eq!(
        &*PickerSpec {
            selected: 0,
            ..picker
        }
        .label(),
        "A"
    );

    crate::events::retain_bindings(|_| false);
    while crate::events::take_for_test().is_some() {}
    decline(vec![
        Action::ShowDialog(Dialog {
            request: 4,
            style: 0,
            input: false,
            secure: false,
            anchor: 0,
            title: String::new(),
            message: String::new(),
            placeholder: String::new(),
            initial: String::new(),
            buttons: vec![],
        }),
        Action::DismissDialog(4),
        Action::Evaluate {
            id: 2,
            request: 5,
            script: String::new(),
        },
    ]);
    assert_eq!(
        crate::events::take_for_test(),
        Some((4, EVENT_DIALOG, DIALOG_DISMISSED, String::new()))
    );
    assert_eq!(
        crate::events::take_for_test().map(|e| (e.1, e.2)),
        Some((EVENT_WEB_SCRIPT, 1.))
    );
    assert!(crate::events::take_for_test().is_none());
}

/// Bytes written by the managed CommandBuffer (tests/DotNative.Tests/NativeControlTests.cs).
const MANAGED_GOLDEN: &[&str] = &[
"444E545603001000B4010000100000000105000000010000000101050000000200000012010500000003000000130105000000040000001404140000",
"00010000000300000002000000030000000400000005040000000100000041270000000200000001000000000200000006000000436F6C6F75720300",
"000052656405000000477265656E421F0000000300000000000100C000995C0ADC080000976E9309DC08000000000000000043260000000400000001",
"000000011500000068747470733A2F2F6578616D706C652E636F6D2F610000000044290000000400000001020000000B0000006578616D706C652E63",
"6F6D0D0000002A2E6578616D706C652E636F6D460C0000000400000004000000686F737445200000000400000007000000140000006A736F6E28646F",
"63756D656E742E7469746C6529491D00000004000000041400000068747470733A2F2F6578616D706C652E6F72672F473E0000000900000001000200",
"0000050000005469746C650600000020446F756E210000000000000000020000000205000000446C6574650106000000436F6E63656C480400000009",
"00000007080000000000A0430000F043",
];

#[test]
fn managed_golden_batch_is_accepted() {
    let hex: String = MANAGED_GOLDEN.concat();
    let bytes: Vec<u8> = (0..hex.len())
        .step_by(2)
        .map(|i| u8::from_str_radix(&hex[i..i + 2], 16).unwrap())
        .collect();
    let mut engine = crate::tests::engine();
    engine.flush(&bytes).unwrap();
    let picker = engine.node(2).unwrap().widget.picker().unwrap().clone();
    assert_eq!((picker.selected, &*picker.placeholder), (1, "Colour"));
    assert_eq!(&*picker.label(), "Green");
    let date = engine.node(3).unwrap().widget.date();
    assert_eq!(
        (date.value, date.min, date.max),
        (JAN_2024, Some(JAN_2024 - DAY), None)
    );
    let web = engine.node(4).unwrap().widget.web();
    assert_eq!(&*web.content, "https://example.com/a");
    assert!(web.restrict && web.javascript);
    assert_eq!(&*web.hosts[1], "*.example.com");
    assert_eq!(&*web.bridge, "host");
    let actions = engine.take_actions();
    assert_eq!(actions.len(), 4);
    match &actions[2] {
        Action::ShowDialog(dialog) => {
            assert_eq!((dialog.request, dialog.style, dialog.anchor), (9, 1, 2));
            assert_eq!(dialog.buttons[0].role, ROLE_DESTRUCTIVE);
            assert_eq!(dialog.cancel_index(), Some(1));
        }
        other => panic!("{other:?}"),
    }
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

#[test]
fn dialog_and_script_events_survive_queue_pressure_and_bindings() {
    crate::events::retain_bindings(|_| false);
    while crate::events::take_for_test().is_some() {}
    // A rebound physical id must not redirect a dialog request id.
    crate::events::rebind(5, 6);
    emit_dialog(5, 1., "text");
    assert_eq!(
        crate::events::take_for_test(),
        Some((5, EVENT_DIALOG, 1., "text".into()))
    );
    emit_script(9, 3, true, "{\"a\":1}");
    for i in 0..2000u32 {
        crate::events::emit(100 + i, 1, 0., String::new());
    }
    assert_eq!(
        crate::events::take_for_test(),
        Some((9, EVENT_WEB_SCRIPT, 0., "3:{\"a\":1}".into()))
    );
    crate::events::retain_bindings(|_| false);
    while crate::events::take_for_test().is_some() {}
    emit_date(3, 10);
    emit_date(3, 11);
    assert_eq!(
        crate::events::take_for_test(),
        Some((3, EVENT_DATE_CHANGED, 0., "11".into()))
    );
    assert!(crate::events::take_for_test().is_none());
}
