use super::*;

#[test]
fn nested_scroll_policy_is_validated_transactionally() {
    let mut e = engine();
    e.flush(
        &BatchBuilder::default()
            .viewport(320., 600.)
            .create(1, 4)
            .root(1)
            .finish(),
    )
    .unwrap();
    assert!(e.node(1).unwrap().contain_scroll);
    let set = |mode| {
        let mut p = 1u32.to_le_bytes().to_vec();
        p.push(mode);
        BatchBuilder::default().op(12, &p).finish()
    };
    e.flush(&set(0)).unwrap();
    assert!(!e.node(1).unwrap().contain_scroll);
    assert!(e.flush(&set(2)).is_err());
    assert!(!e.node(1).unwrap().contain_scroll);
    e.flush(&set(1)).unwrap();
    assert!(e.node(1).unwrap().contain_scroll);
}
pub(super) fn shrink_payload(id: u32, shrink: f32) -> Vec<u8> {
    let mut p = id.to_le_bytes().to_vec();
    p.extend(shrink.to_le_bytes());
    p
}
fn axis_payload(id: u32, axis: u8) -> Vec<u8> {
    let mut p = id.to_le_bytes().to_vec();
    p.push(axis);
    p
}
#[test]
fn shrink_is_opt_in_can_reset_and_rejects_invalid_values() {
    let mut e = engine();
    e.flush(
        &BatchBuilder::default()
            .viewport(100., 100.)
            .create(1, 1)
            .op(8, &layout_payload(1, -1., -1., 1))
            .create(2, 2)
            .text(2, "long")
            .op(8, &layout_payload(2, 200., 20., 0))
            .create(3, 1)
            .op(8, &layout_payload(3, 40., 20., 0))
            .children(1, &[2, 3])
            .root(1)
            .finish(),
    )
    .unwrap();
    assert_eq!(e.frame(2).unwrap().width, 200.);
    e.flush(
        &BatchBuilder::default()
            .op(14, &shrink_payload(2, 1.))
            .finish(),
    )
    .unwrap();
    assert_eq!(e.frame(2).unwrap().width, 60.);
    assert_eq!(e.frame(3).unwrap().x, 60.);
    // A legacy SetLayout command must preserve the separately set shrink factor.
    e.flush(
        &BatchBuilder::default()
            .op(8, &layout_payload(2, 180., 20., 0))
            .finish(),
    )
    .unwrap();
    assert_eq!(e.frame(2).unwrap().width, 60.);
    for value in [-1., f32::NAN, f32::INFINITY] {
        assert!(e
            .flush(
                &BatchBuilder::default()
                    .op(14, &shrink_payload(2, value))
                    .finish()
            )
            .is_err());
        assert_eq!(e.frame(2).unwrap().width, 60.);
    }
    e.flush(
        &BatchBuilder::default()
            .op(14, &shrink_payload(2, 0.))
            .finish(),
    )
    .unwrap();
    assert_eq!(e.frame(2).unwrap().width, 180.);
    // Vertical shrink follows the same policy.
    e.flush(
        &BatchBuilder::default()
            .op(8, &layout_payload(1, -1., -1., 0))
            .op(8, &layout_payload(2, 40., 200., 0))
            .op(14, &shrink_payload(2, 1.))
            .finish(),
    )
    .unwrap();
    assert_eq!(e.frame(2).unwrap().height, 80.);
}
#[test]
fn scroll_axis_is_independent_and_updates_without_replacing_nodes() {
    let mut e = engine();
    e.flush(
        &BatchBuilder::default()
            .viewport(100., 80.)
            .create(1, 4)
            .op(15, &axis_payload(1, 1))
            .create(2, 1)
            .op(8, &layout_payload(2, -1., -1., 1))
            .create(3, 1)
            .op(8, &layout_payload(3, 150., 50., 0))
            .create(4, 1)
            .op(8, &layout_payload(4, 150., 50., 0))
            .children(2, &[3, 4])
            .children(1, &[2])
            .root(1)
            .finish(),
    )
    .unwrap();
    assert_eq!(e.node(1).unwrap().layout.direction, 0);
    assert_eq!(e.node(1).unwrap().scroll_axis, 1);
    assert_eq!(e.frame(1).unwrap().width, 100.);
    assert_eq!(e.frame(4).unwrap().x, 150.);
    // Content extent must be represented by the child frame, used by native hosts.
    assert_eq!(e.frame(2).unwrap().width, 300.);
    assert!(e
        .flush(&BatchBuilder::default().op(15, &axis_payload(1, 2)).finish())
        .is_err());
    assert!(e
        .flush(&BatchBuilder::default().op(15, &axis_payload(2, 1)).finish())
        .is_err());
    assert_eq!(e.node(1).unwrap().scroll_axis, 1);
    e.flush(
        &BatchBuilder::default()
            .op(15, &axis_payload(1, 0))
            .op(8, &layout_payload(2, -1., -1., 0))
            .finish(),
    )
    .unwrap();
    assert_eq!(e.frame(2).unwrap().height, 100.);
    assert_eq!(e.frame(4).unwrap().y, 50.);
}
#[test]
fn sibling_z_order_is_stable_and_skips_layout() {
    let mut e = engine();
    e.flush(&initial()).unwrap();
    let passes = e.layout_passes;
    let original = e.frame(2).unwrap();
    let z = |id: u32, index: i32| {
        let mut p = id.to_le_bytes().to_vec();
        p.extend(index.to_le_bytes());
        p
    };
    for (index, expected) in [
        (1, vec![3, 2]),
        (i32::MAX, vec![3, 2]),
        (i32::MIN, vec![2, 3]),
        (0, vec![2, 3]),
    ] {
        e.flush(&BatchBuilder::default().op(22, &z(2, index)).finish())
            .unwrap();
        assert_eq!(e.node(1).unwrap().paint_children, expected);
        assert_eq!(e.node(1).unwrap().children, vec![2, 3]);
        assert_eq!(e.frame(2).unwrap(), original);
        assert_eq!(e.layout_passes, passes);
    }
    e.flush(&BatchBuilder::default().children(1, &[3, 2]).finish())
        .unwrap();
    assert_eq!(e.node(1).unwrap().paint_children, vec![3, 2]);
    assert_eq!(e.layout_passes, passes + 1);
    let before = e.node(1).unwrap().paint_children.clone();
    assert!(e
        .flush(&BatchBuilder::default().op(22, &z(99, 1)).finish())
        .is_err());
    assert_eq!(e.node(1).unwrap().paint_children, before);
}
