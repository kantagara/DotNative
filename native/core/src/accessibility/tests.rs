use super::*;
use crate::tests::{engine, initial};

#[derive(Default)]
struct Batch(Vec<u8>, u32);
impl Batch {
    fn op(mut self, op: u8, payload: &[u8]) -> Self {
        self.0.push(op);
        self.0.extend((payload.len() as u32).to_le_bytes());
        self.0.extend(payload);
        self.1 += 1;
        self
    }
    fn bytes(&self) -> Vec<u8> {
        let mut bytes = b"DNTV\x01\x00\x10\x00".to_vec();
        bytes.extend(((16 + self.0.len()) as u32).to_le_bytes());
        bytes.extend(self.1.to_le_bytes());
        bytes.extend(&self.0);
        bytes
    }
}
fn text(out: &mut Vec<u8>, value: &str) {
    out.extend((value.len() as u32).to_le_bytes());
    out.extend(value.as_bytes());
}
fn semantics(id: u32, fixed: [u8; 6], sort: f32, label: &str, hint: &str, value: &str) -> Vec<u8> {
    let mut p = id.to_le_bytes().to_vec();
    p.extend(fixed);
    p.extend(sort.to_le_bytes());
    text(&mut p, label);
    text(&mut p, hint);
    text(&mut p, value);
    p
}
fn actions(id: u32, standard: u8, names: &[&str]) -> Vec<u8> {
    let mut p = id.to_le_bytes().to_vec();
    p.push(standard);
    p.push(names.len() as u8);
    for name in names {
        text(&mut p, name);
    }
    p
}
fn announce(id: u32, priority: u8, value: &str) -> Vec<u8> {
    let mut p = id.to_le_bytes().to_vec();
    p.push(priority);
    text(&mut p, value);
    p
}
fn set_text(id: u32, value: &str) -> Vec<u8> {
    let mut p = id.to_le_bytes().to_vec();
    text(&mut p, value);
    p
}
fn none(_: u32, _: &Node, _: Option<&Node>) -> bool {
    false
}

#[test]
fn semantics_and_actions_commit_and_reset() {
    let mut e = engine();
    e.flush(&initial()).unwrap();
    let passes = e.layout_passes;
    e.flush(
        &Batch::default()
            .op(
                50,
                &semantics(
                    1,
                    [2, 3, 0, 2, 1 | 16 | 32, 1],
                    4.5,
                    "Title",
                    "Opens",
                    "3 of 4",
                ),
            )
            .op(51, &actions(3, 7, &["Archive", "Delete"]))
            .bytes(),
    )
    .unwrap();
    // Semantics are presentation-only and never run layout.
    assert_eq!(e.layout_passes, passes);
    let s = &e.node(1).unwrap().semantics;
    assert_eq!(
        (s.role, s.heading, s.expanded, s.flags, s.live),
        (2, 3, 2, 49, 1)
    );
    assert_eq!(
        (s.sort_key, &*s.label, &*s.hint, &*s.value),
        (4.5, "Title", "Opens", "3 of 4")
    );
    let a = &e.node(3).unwrap().accessibility_actions;
    assert_eq!(a.standard, 7);
    assert_eq!(
        a.custom.iter().map(|n| &**n).collect::<Vec<_>>(),
        ["Archive", "Delete"]
    );
    e.flush(
        &Batch::default()
            .op(50, &semantics(1, [0; 6], 0., "", "", ""))
            .op(51, &actions(3, 0, &[]))
            .bytes(),
    )
    .unwrap();
    assert_eq!(e.node(1).unwrap().semantics, Semantics::default());
    assert_eq!(
        e.node(3).unwrap().accessibility_actions,
        AccessibilityActions::default()
    );
}

#[test]
fn malformed_semantics_are_rejected_transactionally() {
    let mut e = engine();
    e.flush(&initial()).unwrap();
    take_requests();
    let long = "x".repeat(4097);
    let names: Vec<String> = (0..33).map(|i| format!("a{i}")).collect();
    let many: Vec<&str> = names.iter().map(String::as_str).collect();
    let mut nan = semantics(1, [0, 0, 0, 0, 32, 0], 0., "", "", "");
    nan[10..14].copy_from_slice(&f32::NAN.to_le_bytes());
    let truncated = semantics(1, [0; 6], 0., "", "", "")[..25].to_vec();
    for (opcode, payload) in [
        (50, semantics(1, [16, 0, 0, 0, 0, 0], 0., "", "", "")),
        (50, semantics(1, [1, 2, 0, 0, 0, 0], 0., "", "", "")),
        (50, semantics(1, [2, 7, 0, 0, 0, 0], 0., "", "", "")),
        (50, semantics(1, [0, 0, 4, 0, 0, 0], 0., "", "", "")),
        (50, semantics(1, [0, 0, 0, 3, 0, 0], 0., "", "", "")),
        (50, semantics(1, [0, 0, 0, 0, 64, 0], 0., "", "", "")),
        (50, semantics(1, [0, 0, 0, 0, 0, 3], 0., "", "", "")),
        (50, semantics(1, [0; 6], 1., "", "", "")),
        (50, nan),
        (50, semantics(1, [0; 6], 0., &long, "", "")),
        (50, semantics(1, [0; 6], 0., "a\0b", "", "")),
        (50, truncated),
        (50, semantics(99, [0; 6], 0., "", "", "")),
        (51, actions(1, 8, &[])),
        (51, actions(1, 0, &["Same", "Same"])),
        (51, actions(1, 0, &["  "])),
        (51, actions(1, 0, &many)),
        (51, actions(99, 1, &[])),
        (52, announce(0, 2, "Saved")),
        (52, announce(0, 0, " ")),
        (52, announce(99, 0, "Saved")),
        (53, 99u32.to_le_bytes().to_vec()),
        (53, 0u32.to_le_bytes().to_vec()),
    ] {
        // Pair each invalid record with valid ones: nothing may commit or leak.
        let batch = Batch::default()
            .op(50, &semantics(2, [5, 0, 0, 0, 0, 0], 0., "changed", "", ""))
            .op(52, &announce(0, 0, "must not leak"))
            .op(opcode, &payload);
        assert!(e.flush(&batch.bytes()).is_err(), "{opcode} {payload:?}");
        assert_eq!(e.node(2).unwrap().semantics, Semantics::default());
        assert!(take_requests().is_empty());
    }
}

#[test]
fn requests_queue_after_commit_and_stay_bounded() {
    let mut e = engine();
    e.flush(&initial()).unwrap();
    take_requests();
    e.flush(
        &Batch::default()
            .op(52, &announce(0, 1, "Saved"))
            .op(53, &3u32.to_le_bytes())
            .bytes(),
    )
    .unwrap();
    assert_eq!(
        take_requests(),
        [
            Request::Announce {
                node: 0,
                assertive: true,
                text: "Saved".into()
            },
            Request::Focus(3)
        ]
    );
    for index in 0..40 {
        e.flush(
            &Batch::default()
                .op(52, &announce(2, 0, &format!("m{index}")))
                .bytes(),
        )
        .unwrap();
    }
    let pending = take_requests();
    assert_eq!(pending.len(), MAX_PENDING);
    assert!(matches!(&pending[0], Request::Announce { text, .. } if text == "m8"));
}

#[test]
fn plan_merges_labels_orders_children_and_announces_live_regions() {
    let mut e = engine();
    e.flush(&initial()).unwrap();
    take_requests();
    // A container with a control role merges descendant text; explicit order.
    let previous = e.presentation_nodes();
    e.flush(
        &Batch::default()
            .op(50, &semantics(1, [1, 0, 0, 0, 0, 2], 0., "", "", ""))
            .op(50, &semantics(3, [0, 0, 0, 0, 32, 0], -1., "", "", ""))
            .bytes(),
    )
    .unwrap();
    let get = |id: u32| e.node(id);
    assert_eq!(label(&get, 1), "é\0🙂, button");
    assert_eq!(ordered_children(&get, 1), Some(vec![3, 2]));
    let first = plan(&previous, &e, &[], none, true);
    assert_eq!(first.nodes, [1, 3]);
    assert_eq!(first.orders, [1]);
    assert!(take_requests().is_empty());
    // A descendant text change refreshes the merged ancestor and announces.
    let previous = e.presentation_nodes();
    e.flush(&Batch::default().op(2, &set_text(3, "pressed")).bytes())
        .unwrap();
    let second = plan(&previous, &e, &[], none, true);
    assert_eq!(second.nodes, [1]);
    assert!(second.orders.is_empty());
    assert_eq!(
        take_requests(),
        [Request::Announce {
            node: 1,
            assertive: true,
            text: "é\0🙂, pressed".into()
        }]
    );
    // Adapters with native live regions suppress synthesized announcements.
    let previous = e.presentation_nodes();
    e.flush(&Batch::default().op(2, &set_text(3, "again")).bytes())
        .unwrap();
    plan(&previous, &e, &[], none, false);
    assert!(take_requests().is_empty());
    // Hidden descendants are excluded; dropping the key clears the order.
    let previous = e.presentation_nodes();
    e.flush(
        &Batch::default()
            .op(50, &semantics(2, [0, 0, 0, 0, 8, 0], 0., "", "", ""))
            .op(50, &semantics(3, [0; 6], 0., "", "", ""))
            .bytes(),
    )
    .unwrap();
    let get = |id: u32| e.node(id);
    assert_eq!(label(&get, 1), "again");
    let third = plan(&previous, &e, &[], none, false);
    assert_eq!(third.nodes, [1, 2, 3]);
    assert_eq!(third.orders, [1]);
    assert_eq!(ordered_children(&get, 1), None);
    // A fresh presenter applies every node with semantics.
    let fresh = plan(&im::HashMap::new(), &e, &[], none, false);
    assert_eq!(fresh.nodes, [1, 2]);
    // Re-sending identical semantics does no presentation work.
    let previous = e.presentation_nodes();
    e.flush(
        &Batch::default()
            .op(50, &semantics(2, [0, 0, 0, 0, 8, 0], 0., "", "", ""))
            .bytes(),
    )
    .unwrap();
    assert_eq!(plan(&previous, &e, &[], none, true), Plan::default());
    // Natively replaced elements are reapplied even without a semantic change.
    let replaced = plan(&previous, &e, &[], |id, _, _| id == 2, true);
    assert_eq!(replaced.nodes, [2]);
}
