use super::*;

#[test]
fn header_payload_is_bounded_and_transactional() {
    let mut e = engine();
    let mut initial = BatchBuilder::default();
    initial.viewport(320., 600.).create(1, 13).root(1);
    e.flush(&initial.finish()).unwrap();
    let payload = |flags: u32, count: u32, title: &[u8]| {
        let mut bytes = vec![];
        for value in [1u32, flags, count, 0, title.len() as u32] {
            bytes.extend(value.to_le_bytes());
        }
        bytes.extend(title);
        BatchBuilder::default().op(11, &bytes).finish()
    };
    e.flush(&payload(3, 1, b"Filter")).unwrap();
    for bad in [
        payload(16, 1, b"Filter"),
        payload(3, 33, b"Filter"),
        payload(3, 1, &[255]),
        payload(3, 1, b""),
    ] {
        assert!(e.flush(&bad).is_err());
        assert_eq!(&*e.node(1).unwrap().header.actions[0], "Filter");
    }
    e.flush(&payload(2, 1, b"Edit")).unwrap();
    assert!(!e.node(1).unwrap().header.visible);
}
#[test]
fn toolbar_leaves_a_bounded_scroll_viewport() {
    let mut e = engine();
    let mut batch = BatchBuilder::default();
    batch
        .viewport(320., 600.)
        .create(1, 1)
        .create(2, 13)
        .create(3, 4)
        .create(4, 1);
    for id in 5..105 {
        batch.create(id, 2).text(id, "row");
    }
    let layout = |id: u32, height: f32, grow: f32| {
        let mut p = id.to_le_bytes().to_vec();
        for value in [-1f32, height, 0., grow] {
            p.extend(value.to_le_bytes());
        }
        p.extend([0u8; 4]);
        p
    };
    batch
        .op(8, &layout(2, 56., 0.))
        .op(8, &layout(3, 0., 1.))
        .children(4, &(5..105).collect::<Vec<_>>())
        .children(3, &[4])
        .children(1, &[2, 3])
        .root(1);
    e.flush(&batch.finish()).unwrap();
    assert_eq!(e.frame(3).unwrap().y, 56.);
    assert_eq!(e.frame(3).unwrap().height, 544.);
    assert_eq!(e.frame(4).unwrap().height, 2000.);
    e.flush(&BatchBuilder::default().op(8, &layout(2, 0., 0.)).finish())
        .unwrap();
    assert_eq!(e.frame(3).unwrap().height, 600.);
    assert_eq!(e.frame(4).unwrap().height, 2000.);
}
#[test]
fn header_opacity_survives_other_header_updates() {
    let mut e = engine();
    e.flush(
        &BatchBuilder::default()
            .viewport(320., 600.)
            .create(1, 11)
            .root(1)
            .finish(),
    )
    .unwrap();
    let opacity = |value: f32| {
        let mut p = 1u32.to_le_bytes().to_vec();
        p.extend(value.to_le_bytes());
        BatchBuilder::default().op(13, &p).finish()
    };
    e.flush(&opacity(0.5)).unwrap();
    let flags: Vec<u8> = [1u32, 11, 0, 0]
        .iter()
        .flat_map(|n| n.to_le_bytes())
        .collect();
    e.flush(&BatchBuilder::default().op(11, &flags).finish())
        .unwrap();
    assert_eq!(e.node(1).unwrap().header.opacity, 0.5);
    assert!(e.node(1).unwrap().header.large_title);
    for invalid in [-1., 1.1, f32::NAN] {
        assert!(e.flush(&opacity(invalid)).is_err());
    }
    assert_eq!(e.node(1).unwrap().header.opacity, 0.5);
}
#[test]
fn header_opacity_only_relayouts_when_page_inset_policy_changes() {
    let mut control = 1u32.to_le_bytes().to_vec();
    for value in [1f32, 0., 1.] {
        control.extend(value.to_le_bytes());
    }
    control.extend([0u8; 12]);
    let mut e = engine();
    e.flush(
        &BatchBuilder::default()
            .viewport(320., 600.)
            .create(1, 10)
            .create(2, 11)
            .create(3, 1)
            .children(2, &[3])
            .children(1, &[2])
            .op(9, &control)
            .root(1)
            .finish(),
    )
    .unwrap();
    let set_opacity = |value: f32| {
        let mut payload = 2u32.to_le_bytes().to_vec();
        payload.extend(value.to_le_bytes());
        BatchBuilder::default().op(13, &payload).finish()
    };
    assert_eq!(e.frame(3).unwrap().height, 546.);
    e.flush(&set_opacity(0.5)).unwrap();
    assert_eq!(e.frame(3).unwrap().height, 600.);
    let passes = e.layout_passes;
    e.flush(&set_opacity(0.25)).unwrap();
    assert_eq!(e.layout_passes, passes);
    e.flush(&set_opacity(1.)).unwrap();
    assert_eq!(e.layout_passes, passes + 1);
    assert_eq!(e.frame(3).unwrap().height, 546.);
}
