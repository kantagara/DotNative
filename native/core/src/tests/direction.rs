use super::*;

fn direction_payload(target: u32, direction: u8) -> Vec<u8> {
    let mut p = target.to_le_bytes().to_vec();
    p.push(direction);
    p
}
fn alignment_layout(id: u32, main: u8, cross: u8) -> Vec<u8> {
    let mut p = layout_payload(id, -1., -1., 1);
    p[21] = main;
    p[22] = cross;
    p
}
#[test]
fn application_rtl_mirrors_flex_rows_edges_and_insets() {
    let mut e = engine();
    let mut b = BatchBuilder::default();
    b.viewport(200., 100.)
        .create(1, 1)
        .create(2, 2)
        .create(3, 2)
        .children(1, &[2, 3])
        .root(1)
        .op(8, &layout_payload(1, 200., 100., 1));
    e.flush(&b.finish()).unwrap();
    assert_eq!((e.frame(2).unwrap().x, e.frame(3).unwrap().x), (0., 40.));
    e.flush(
        &BatchBuilder::default()
            .op(75, &direction_payload(0, 2))
            .finish(),
    )
    .unwrap();
    assert_eq!(e.base_direction(), 2);
    assert!(e.node(2).unwrap().is_rtl());
    // Row main axis starts at the right edge.
    assert_eq!((e.frame(2).unwrap().x, e.frame(3).unwrap().x), (160., 120.));
    // Justify end now packs at the physical left.
    e.flush(
        &BatchBuilder::default()
            .op(8, &alignment_layout(1, 2, 0))
            .finish(),
    )
    .unwrap();
    assert_eq!((e.frame(2).unwrap().x, e.frame(3).unwrap().x), (40., 0.));
    // Logical inline padding: start maps to the physical right in RTL.
    let mut adv = vec![0; 56];
    adv[0..4].copy_from_slice(&1u32.to_le_bytes());
    adv[8..12].copy_from_slice(&(-1f32).to_le_bytes());
    adv[12..16].copy_from_slice(&(-1f32).to_le_bytes());
    adv[24..28].copy_from_slice(&10f32.to_le_bytes());
    adv[40] = 4;
    adv[44..46].copy_from_slice(&1u16.to_le_bytes());
    adv[48..50].copy_from_slice(&1u16.to_le_bytes());
    e.flush(
        &BatchBuilder::default()
            .op(8, &alignment_layout(1, 0, 0))
            .op(20, &adv)
            .finish(),
    )
    .unwrap();
    assert_eq!(e.node(1).unwrap().padding()[2], 10.);
    assert_eq!(e.frame(2).unwrap().x, 150.);
    // Per-node override back to LTR wins over the application direction.
    e.flush(
        &BatchBuilder::default()
            .op(75, &direction_payload(1, 1))
            .finish(),
    )
    .unwrap();
    assert!(!e.node(2).unwrap().is_rtl());
    assert_eq!(e.frame(2).unwrap().x, 10.);
    // Inherit again, then reset the base direction.
    e.flush(
        &BatchBuilder::default()
            .op(75, &direction_payload(1, 0))
            .finish(),
    )
    .unwrap();
    assert!(e.node(2).unwrap().is_rtl());
    e.flush(
        &BatchBuilder::default()
            .op(75, &direction_payload(0, 0))
            .finish(),
    )
    .unwrap();
    assert_eq!(e.base_direction(), 1);
    // Logical start padding follows the direction back to the physical left.
    assert_eq!(e.frame(2).unwrap().x, 10.);
}
#[test]
fn layout_direction_and_mirroring_reject_malformed_payloads_transactionally() {
    let mut e = engine();
    let mut b = BatchBuilder::default();
    b.viewport(100., 100.)
        .create(1, 1)
        .create(2, 8)
        .create(3, 2)
        .children(1, &[2, 3])
        .root(1);
    e.flush(&b.finish()).unwrap();
    let mirror = |id: u32, v: u8| {
        let mut p = id.to_le_bytes().to_vec();
        p.push(v);
        p
    };
    e.flush(
        &BatchBuilder::default()
            .op(76, &mirror(2, 1))
            .op(75, &direction_payload(0, 2))
            .finish(),
    )
    .unwrap();
    assert!(e.node(2).unwrap().mirrored());
    assert!(!e.node(3).unwrap().mirrored());
    for bad in [
        BatchBuilder::default()
            .op(75, &direction_payload(0, 3))
            .finish(),
        BatchBuilder::default().op(75, &[0, 0, 0, 0]).finish(),
        BatchBuilder::default().op(75, &[0, 0, 0, 0, 1, 0]).finish(),
        BatchBuilder::default().op(76, &mirror(2, 2)).finish(),
        BatchBuilder::default().op(76, &mirror(0, 1)).finish(),
        // Text cannot be mirrored; the whole batch, including the reset, is rejected.
        BatchBuilder::default()
            .op(75, &direction_payload(0, 1))
            .op(76, &mirror(3, 1))
            .finish(),
        BatchBuilder::default()
            .op(75, &direction_payload(0, 1))
            .op(75, &direction_payload(99, 2))
            .finish(),
    ] {
        assert!(e.flush(&bad).is_err());
        assert_eq!(e.base_direction(), 2);
        assert!(e.node(2).unwrap().mirrored());
    }
    e.flush(&BatchBuilder::default().op(76, &mirror(2, 0)).finish())
        .unwrap();
    assert!(!e.node(2).unwrap().mirrored());
}
