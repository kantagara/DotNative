use super::*;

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
        .flush(
            &BatchBuilder::default()
                .picker(2, 1, &["Red", "Green"])
                .finish(),
        )
        .unwrap();
    let spec = engine.node(2).unwrap().widget.picker().unwrap().clone();
    assert_eq!(spec.selected, 1);
    assert_eq!(&*spec.items[1], "Green");
    assert_eq!(&*spec.placeholder, "Choose");
    for bad in [
        BatchBuilder::default()
            .picker(2, 2, &["Red", "Green"])
            .finish(),
        BatchBuilder::default().picker(2, -2, &["Red"]).finish(),
        // Wrong kind, after a valid change in the same batch.
        BatchBuilder::default()
            .picker(2, 0, &["Blue"])
            .picker(3, 0, &["Blue"])
            .finish(),
    ] {
        assert!(engine.flush(&bad).is_err());
        assert_eq!(engine.node(2).unwrap().widget.picker().unwrap(), &spec);
    }
    let mut truncated = BatchBuilder::default().picker(2, 0, &["Red"]).finish();
    truncated.truncate(truncated.len() - 1);
    assert!(engine.flush(&truncated).is_err());
    // Empty option lists with no selection are legal.
    engine
        .flush(&BatchBuilder::default().picker(2, -1, &[]).finish())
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
fn dialogs_are_validated() {
    let mut engine = mounted();
    for bad in [
        BatchBuilder::default()
            .dialog(0, 0, 0, 0, &[(0, "OK")])
            .finish(),
        BatchBuilder::default()
            .dialog(1, 2, 0, 0, &[(0, "OK")])
            .finish(),
        BatchBuilder::default()
            .dialog(1, 0, 2, 0, &[(0, "OK")])
            .finish(),
        BatchBuilder::default()
            .dialog(1, 1, 1, 0, &[(0, "OK")])
            .finish(),
        BatchBuilder::default().dialog(1, 0, 0, 0, &[]).finish(),
        BatchBuilder::default()
            .dialog(1, 0, 0, 0, &[(3, "OK")])
            .finish(),
        BatchBuilder::default()
            .dialog(1, 0, 0, 0, &[(0, "  ")])
            .finish(),
        BatchBuilder::default()
            .dialog(1, 0, 0, 0, &[(1, "A"), (1, "B")])
            .finish(),
        BatchBuilder::default()
            .dialog(1, 0, 0, 99, &[(0, "OK")])
            .finish(),
        BatchBuilder::default()
            .dialog(1, 0, 0, 0, &[(0, "OK"); 9])
            .finish(),
        BatchBuilder::default().dismiss(0).finish(),
    ] {
        assert!(engine.flush(&bad).is_err());
        assert!(engine.take_actions().is_empty());
    }
    engine
        .flush(
            &BatchBuilder::default()
                .dialog(1, 0, 3, 0, &[(0, "OK"), (1, "Cancel")])
                .finish(),
        )
        .unwrap();
    match &engine.take_actions()[0] {
        Action::ShowDialog(d) => assert!(d.input && d.secure),
        other => panic!("{other:?}"),
    }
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
