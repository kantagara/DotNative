use super::*;

fn extended_layout_payload(
    id: u32,
    margin: [f32; 4],
    limits: [f32; 5],
    wrap: u8,
    align: u8,
    padding: [f32; 4],
) -> Vec<u8> {
    let mut p = id.to_le_bytes().to_vec();
    for value in margin.into_iter().chain(limits) {
        p.extend(value.to_le_bytes());
    }
    p.extend([wrap, align]);
    for value in padding {
        p.extend(value.to_le_bytes());
    }
    p
}
#[test]
fn extended_layout_applies_constraints_margins_padding_and_resets() {
    let mut e = engine();
    let mut b = BatchBuilder::default();
    b.create(1, 1)
        .create(2, 2)
        .text(2, "content")
        .children(1, &[2])
        .root(1)
        .viewport(200., 200.);
    b.op(
        16,
        &extended_layout_payload(
            2,
            [10., 20., 30., 40.],
            [60., 50., 100., 80., -1.],
            0,
            2,
            [2., 3., 4., 5.],
        ),
    );
    e.flush(&b.finish()).unwrap();
    let frame = e.frame(2).unwrap();
    assert_eq!(
        (frame.x, frame.y, frame.width, frame.height),
        (10., 20., 60., 50.)
    );
    assert_eq!(e.node(2).unwrap().padding(), [2., 3., 4., 5.]);
    let mut reset = BatchBuilder::default();
    reset.op(
        16,
        &extended_layout_payload(2, [0.; 4], [-1.; 5], 0, 0, [-1.; 4]),
    );
    e.flush(&reset.finish()).unwrap();
    assert_eq!(e.frame(2).unwrap().width, 200.);
    assert_eq!(e.frame(2).unwrap().y, 0.);
    for bad in [f32::NAN, f32::INFINITY, -2.] {
        let mut invalid = BatchBuilder::default();
        invalid.op(
            16,
            &extended_layout_payload(2, [0.; 4], [bad, -1., -1., -1., -1.], 0, 0, [-1.; 4]),
        );
        assert!(e.flush(&invalid.finish()).is_err());
        assert_eq!(e.frame(2).unwrap().width, 200.);
    }
    for (wrap, align, limits, padding) in [
        (3, 0, [-1.; 5], [-1.; 4]),
        (0, 5, [-1.; 5], [-1.; 4]),
        (0, 0, [100., -1., 50., -1., -1.], [-1.; 4]),
        (0, 0, [-1.; 5], [0., -1., -1., -1.]),
    ] {
        let mut invalid = BatchBuilder::default();
        invalid.op(
            16,
            &extended_layout_payload(2, [0.; 4], limits, wrap, align, padding),
        );
        assert!(e.flush(&invalid.finish()).is_err());
    }
}
#[test]
fn extended_layout_wrap_and_basis_change_real_frames() {
    let mut e = engine();
    let mut b = BatchBuilder::default();
    b.create(1, 1)
        .create(2, 2)
        .create(3, 2)
        .children(1, &[2, 3])
        .root(1)
        .viewport(100., 100.);
    b.op(8, &layout_payload(1, -1., -1., 1));
    b.op(
        16,
        &extended_layout_payload(1, [0.; 4], [-1.; 5], 1, 0, [-1.; 4]),
    );
    for id in [2, 3] {
        b.op(
            16,
            &extended_layout_payload(id, [0.; 4], [-1., -1., -1., -1., 60.], 0, 2, [-1.; 4]),
        );
    }
    e.flush(&b.finish()).unwrap();
    assert_eq!(e.frame(2).unwrap().width, 60.);
    assert_eq!(e.frame(3).unwrap().x, 0.);
    assert!(e.frame(3).unwrap().y > e.frame(2).unwrap().y);
}
fn behavior_payload(
    id: u32,
    width: f32,
    ratio: f32,
    position: u8,
    visibility: u8,
    mask: u8,
    insets: [f32; 4],
) -> Vec<u8> {
    let mut p = id.to_le_bytes().to_vec();
    for v in [width, -1., ratio] {
        p.extend(v.to_le_bytes());
    }
    p.extend([position, visibility, mask, 0]);
    for v in insets {
        p.extend(v.to_le_bytes());
    }
    p
}
#[test]
fn percentage_absolute_aspect_ratio_and_visibility_affect_layout_and_reset() {
    let mut e = engine();
    let mut b = BatchBuilder::default();
    b.create(1, 1)
        .create(2, 1)
        .create(3, 1)
        .children(1, &[2, 3])
        .root(1)
        .viewport(200., 300.);
    b.op(8, &layout_payload(3, 30., 30., 0));
    b.op(
        16,
        &extended_layout_payload(2, [0.; 4], [-1.; 5], 0, 2, [-1.; 4]),
    );
    b.op(
        19,
        &behavior_payload(2, 50., 2., 1, 0, 3, [10., 20., 0., 0.]),
    );
    e.flush(&b.finish()).unwrap();
    let f = e.frame(2).unwrap();
    assert_eq!((f.x, f.y, f.width, f.height), (10., 20., 100., 50.));
    assert_eq!(e.frame(3).unwrap().y, 0.);
    e.flush(
        &BatchBuilder::default()
            .op(19, &behavior_payload(2, 50., 2., 0, 1, 0, [0.; 4]))
            .finish(),
    )
    .unwrap();
    assert_eq!(e.frame(3).unwrap().y, 50.); // hidden retains its layout space
    e.flush(
        &BatchBuilder::default()
            .op(19, &behavior_payload(2, 50., 2., 0, 2, 0, [0.; 4]))
            .finish(),
    )
    .unwrap();
    assert_eq!(e.frame(2).unwrap().width, 0.);
    assert_eq!(e.frame(3).unwrap().y, 0.);
    e.flush(
        &BatchBuilder::default()
            .op(19, &behavior_payload(2, 50., 2., 0, 0, 0, [0.; 4]))
            .finish(),
    )
    .unwrap();
    assert_eq!(e.frame(3).unwrap().y, 50.);
    for p in [
        behavior_payload(2, -2., 2., 0, 0, 0, [0.; 4]),
        behavior_payload(2, 50., 0., 0, 0, 0, [0.; 4]),
        behavior_payload(2, 50., 2., 0, 3, 0, [0.; 4]),
        behavior_payload(2, 50., 2., 0, 0, 16, [0.; 4]),
        behavior_payload(2, 50., 2., 0, 0, 1, [f32::NAN; 4]),
    ] {
        assert!(e
            .flush(&BatchBuilder::default().op(19, &p).finish())
            .is_err());
        assert_eq!(e.frame(3).unwrap().y, 50.);
    }
}
fn advanced_payload(id: u32, grid: bool, flow: u8) -> Vec<u8> {
    let mut p = vec![0; 56];
    p[0..4].copy_from_slice(&id.to_le_bytes());
    p[4] = flow;
    p[5] = 1;
    p[7] = grid as u8;
    p[8..12].copy_from_slice(&8f32.to_le_bytes());
    p[12..16].copy_from_slice(&10f32.to_le_bytes());
    p[44..46].copy_from_slice(&1u16.to_le_bytes());
    p[48..50].copy_from_slice(&1u16.to_le_bytes());
    if grid {
        p[50..52].copy_from_slice(&2u16.to_le_bytes());
        for (unit, value) in [(1, 50f32), (3, 1f32)] {
            p.push(unit);
            p.extend(value.to_le_bytes());
        }
    }
    p
}
#[test]
fn grid_gaps_rtl_inheritance_and_reset_change_geometry() {
    let mut e = engine();
    let mut b = BatchBuilder::default();
    b.create(1, 1)
        .create(2, 2)
        .create(3, 2)
        .create(4, 2)
        .children(1, &[2, 3, 4])
        .root(1)
        .viewport(200., 100.);
    b.op(20, &advanced_payload(1, true, 1));
    e.flush(&b.finish()).unwrap();
    assert_eq!(
        (e.frame(2).unwrap().x, e.frame(2).unwrap().width),
        (0., 50.)
    );
    assert_eq!(
        (e.frame(3).unwrap().x, e.frame(3).unwrap().width),
        (60., 140.)
    );
    assert_eq!(e.frame(4).unwrap().y, 28.);
    let mut rtl = advanced_payload(1, true, 2);
    rtl[24..28].copy_from_slice(&12f32.to_le_bytes());
    rtl[28..32].copy_from_slice(&4f32.to_le_bytes());
    rtl[40] = 12;
    e.flush(&BatchBuilder::default().op(20, &rtl).finish())
        .unwrap();
    assert_eq!(e.node(2).unwrap().resolved_flow, 2);
    assert_eq!(e.node(1).unwrap().padding(), [4., 0., 12., 0.]);
    assert_eq!(e.frame(2).unwrap().x, 138.);
    let mut reset = advanced_payload(1, false, 0);
    reset[8..16].copy_from_slice(&[0; 8]);
    e.flush(&BatchBuilder::default().op(20, &reset).finish())
        .unwrap();
    assert_eq!(e.node(2).unwrap().resolved_flow, 1);
    assert_eq!(e.frame(2).unwrap().width, 200.);
    assert_eq!(e.frame(3).unwrap().y, 20.);
    for index in [4, 5, 6, 7, 40, 41, 54] {
        let mut bad = reset.clone();
        bad[index] = 255;
        assert!(e
            .flush(&BatchBuilder::default().op(20, &bad).finish())
            .is_err());
        assert_eq!(e.frame(2).unwrap().width, 200.);
    }
}
