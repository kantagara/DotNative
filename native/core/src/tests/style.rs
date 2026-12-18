use super::*;

fn visual_payload(id: u32, opacity: f32) -> Vec<u8> {
    let mut p = id.to_le_bytes().to_vec();
    p.extend(opacity.to_le_bytes());
    p.extend(2f32.to_le_bytes());
    p.extend([255, 0, 0, 255]);
    p.extend([0, 0, 0, 128]);
    for value in [4f32, -2., 3., 5., 6., 1., 1., 30.] {
        p.extend(value.to_le_bytes());
    }
    p.push(0);
    p
}
#[test]
fn visual_styles_are_transactional_and_do_not_relayout() {
    let mut e = engine();
    e.flush(&initial()).unwrap();
    let frame = e.frame(2).unwrap();
    let passes = e.layout_passes;
    e.flush(
        &BatchBuilder::default()
            .op(17, &visual_payload(2, 0.5))
            .finish(),
    )
    .unwrap();
    assert_eq!(e.frame(2).unwrap(), frame);
    assert_eq!(e.layout_passes, passes);
    assert_eq!(e.node(2).unwrap().visual.opacity, 0.5);
    for opacity in [-1., 1.01, f32::NAN, f32::INFINITY] {
        assert!(e
            .flush(
                &BatchBuilder::default()
                    .op(17, &visual_payload(2, opacity))
                    .finish()
            )
            .is_err());
        assert_eq!(e.node(2).unwrap().visual.opacity, 0.5);
    }
    let mut invalid = visual_payload(2, 1.);
    invalid[52] = 2;
    assert!(e
        .flush(&BatchBuilder::default().op(17, &invalid).finish())
        .is_err());
    for end in 0..53 {
        assert!(parse(
            &BatchBuilder::default()
                .op(17, &visual_payload(2, 1.)[..end])
                .finish()
        )
        .is_err());
    }
}
#[test]
fn platform_style_validation_precedes_presentation_commit() {
    struct LimitedMeasure;
    impl Measure for LimitedMeasure {
        fn validate_style(&self, node: &Node) -> Result<()> {
            if node.visual.rotation != 0. {
                Err(Error::Measurement("unsupported test style"))
            } else {
                Ok(())
            }
        }
        fn measure(
            &mut self,
            n: &Node,
            k: Size<Option<f32>>,
            a: Size<AvailableSpace>,
        ) -> Result<Size<f32>> {
            FixtureMeasure.measure(n, k, a)
        }
    }
    let mut e = Engine::new(Box::new(LimitedMeasure));
    e.flush(&initial()).unwrap();
    assert!(e
        .flush(
            &BatchBuilder::default()
                .op(17, &visual_payload(2, 0.5))
                .finish()
        )
        .is_err());
    assert_eq!(e.node(2).unwrap().visual.opacity, 1.);
}
fn gradient_payload(id: u32, kind: u8) -> Vec<u8> {
    let mut p = id.to_le_bytes().to_vec();
    p.extend([kind, if kind == 0 { 0 } else { 2 }]);
    for v in [0f32, 0., 1., 0.] {
        p.extend(v.to_le_bytes());
    }
    if kind != 0 {
        p.extend(0f32.to_le_bytes());
        p.extend([255, 0, 0, 255]);
        p.extend(1f32.to_le_bytes());
        p.extend([0, 0, 255, 255]);
    }
    p
}
#[test]
fn gradient_parser_interpolation_reset_and_atomic_rejection() {
    let mut e = engine();
    e.flush(&initial()).unwrap();
    let frame = e.frame(2).unwrap();
    e.flush(
        &BatchBuilder::default()
            .op(21, &gradient_payload(1, 1))
            .finish(),
    )
    .unwrap();
    let g = e.node(1).unwrap().gradient.as_ref().unwrap();
    assert_eq!(g.sample(50., 0., 100., 100.), [128, 0, 128, 255]);
    assert_eq!(g.sample(0., 0., 100., 100.), [255, 0, 0, 255]);
    assert_eq!(e.frame(2).unwrap(), frame);
    for (index, value) in [(4, 4), (5, 1)] {
        let mut p = gradient_payload(1, 1);
        p[index] = value;
        assert!(e
            .flush(&BatchBuilder::default().op(21, &p).finish())
            .is_err());
        assert!(e.node(1).unwrap().gradient.is_some());
    }
    let mut p = gradient_payload(1, 1);
    p[30..34].copy_from_slice(&0f32.to_le_bytes());
    assert!(parse(&BatchBuilder::default().op(21, &p).finish()).is_err());
    e.flush(
        &BatchBuilder::default()
            .op(21, &gradient_payload(1, 0))
            .finish(),
    )
    .unwrap();
    assert!(e.node(1).unwrap().gradient.is_none());
}
#[test]
fn box_decoration_is_transactional_and_presentation_only() {
    let mut e = Engine::new(Box::new(FixtureMeasure));
    e.flush(&initial()).unwrap();
    let passes = e.layout_passes;
    let mut p = 1u32.to_le_bytes().to_vec();
    p.push(31);
    for r in [24f32, 0., 12., 4.] {
        p.extend(r.to_le_bytes());
    }
    for i in 0..4 {
        p.extend(3f32.to_le_bytes());
        p.extend([255, 0, 0, 255, i % 3]);
    }
    e.flush(&BatchBuilder::default().op(26, &p).finish())
        .unwrap();
    let expected = e.node(1).unwrap().decoration;
    assert_eq!(expected.corners, Some([24., 0., 12., 4.]));
    for (offset, bytes) in [
        (4, vec![32]),
        (29, vec![3]),
        (5, f32::NAN.to_le_bytes().to_vec()),
        (21, (-1f32).to_le_bytes().to_vec()),
    ] {
        let mut bad = p.clone();
        bad[offset..offset + bytes.len()].copy_from_slice(&bytes);
        assert!(e
            .flush(&BatchBuilder::default().op(26, &bad).finish())
            .is_err());
        assert_eq!(e.node(1).unwrap().decoration, expected);
    }
    p[4..].fill(0);
    e.flush(&BatchBuilder::default().op(26, &p).finish())
        .unwrap();
    assert_eq!(e.node(1).unwrap().decoration, Default::default());
    assert_eq!(e.layout_passes, passes);
}
#[test]
fn enabled_updates_are_transactional_and_skip_layout() {
    let mut e = Engine::new(Box::new(FixtureMeasure));
    e.flush(&BatchBuilder::default().create(1, 3).root(1).finish())
        .unwrap();
    let passes = e.layout_passes;
    for enabled in [0, 1] {
        e.flush(
            &BatchBuilder::default()
                .op(27, &[1, 0, 0, 0, enabled])
                .finish(),
        )
        .unwrap();
        assert_eq!(e.node(1).unwrap().enabled, enabled == 1);
    }
    assert!(e
        .flush(&BatchBuilder::default().op(27, &[1, 0, 0, 0, 2]).finish())
        .is_err());
    assert!(e.node(1).unwrap().enabled);
    assert_eq!(e.layout_passes, passes);
    assert!(e
        .flush(
            &BatchBuilder::default()
                .create(2, 2)
                .op(27, &[2, 0, 0, 0, 0])
                .finish()
        )
        .is_err());
    assert!(e.node(2).is_none());
}
