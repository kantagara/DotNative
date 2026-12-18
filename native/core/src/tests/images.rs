use super::*;

#[test]
fn image_presentation_updates_reset_without_measurement_and_reject_invalid_targets() {
    let mut e = engine();
    e.flush(
        &BatchBuilder::default()
            .create(1, 1)
            .create(2, 8)
            .children(1, &[2])
            .root(1)
            .viewport(100., 100.)
            .finish(),
    )
    .unwrap();
    let passes = e.layout_passes;
    for fit in [1, 2, 3, 4, 0] {
        let mut p = 2u32.to_le_bytes().to_vec();
        p.push(fit);
        e.flush(&BatchBuilder::default().op(23, &p).finish())
            .unwrap();
        assert_eq!(e.node(2).unwrap().image_fit, fit);
        assert_eq!(e.layout_passes, passes);
    }
    let mut tint = 2u32.to_le_bytes().to_vec();
    tint.extend([1, 10, 20, 30, 128]);
    e.flush(&BatchBuilder::default().op(24, &tint).finish())
        .unwrap();
    assert_eq!(e.node(2).unwrap().image_tint, Some([10, 20, 30, 128]));
    tint[4] = 0;
    e.flush(&BatchBuilder::default().op(24, &tint).finish())
        .unwrap();
    assert_eq!(e.node(2).unwrap().image_tint, None);
    assert_eq!(e.layout_passes, passes);
    tint[4] = 2;
    assert!(e
        .flush(&BatchBuilder::default().op(24, &tint).finish())
        .is_err());
    assert!(e
        .flush(&BatchBuilder::default().op(23, &[2, 0, 0, 0, 5]).finish())
        .is_err());
    assert!(e
        .flush(&BatchBuilder::default().op(23, &[1, 0, 0, 0, 1]).finish())
        .is_err());
    assert!(e
        .flush(
            &BatchBuilder::default()
                .op(24, &[1, 0, 0, 0, 1, 255, 0, 0, 255])
                .finish()
        )
        .is_err());
    assert_eq!(e.node(2).unwrap().image_fit, 0);
}
#[test]
fn image_fit_centers_crop_scale_and_no_upscale_modes() {
    use crate::image_fit::rect;
    assert_eq!(rect(0, [200., 100.], [100., 100.]), [0., 25., 100., 50.]);
    assert_eq!(rect(1, [200., 100.], [100., 100.]), [-50., 0., 200., 100.]);
    assert_eq!(rect(2, [200., 100.], [100., 100.]), [0., 0., 100., 100.]);
    assert_eq!(rect(3, [20., 10.], [100., 100.]), [40., 45., 20., 10.]);
    assert_eq!(rect(4, [20., 10.], [100., 100.]), [40., 45., 20., 10.]);
    assert_eq!(rect(4, [200., 100.], [100., 100.]), [0., 25., 100., 50.]);
    assert_eq!(rect(1, [100., 200.], [100., 100.]), [0., -50., 100., 200.]);
    assert_eq!(rect(0, [0., 100.], [100., 100.]), [0.; 4]);
}
#[test]
fn background_assets_validate_before_presentation_commit_without_reflow() {
    struct AssetMeasure(std::rc::Rc<std::cell::Cell<usize>>);
    impl Measure for AssetMeasure {
        fn measure(
            &mut self,
            node: &Node,
            known: Size<Option<f32>>,
            available: Size<AvailableSpace>,
        ) -> Result<Size<f32>> {
            if node.kind == Kind::Image {
                self.0.set(self.0.get() + 1);
                if &*node.image == b"bad" {
                    return Err(Error::Measurement("invalid background asset"));
                }
            }
            FixtureMeasure.measure(node, known, available)
        }
    }
    let calls = std::rc::Rc::new(std::cell::Cell::new(0));
    let mut e = Engine::new(Box::new(AssetMeasure(calls.clone())));
    e.flush(&initial()).unwrap();
    let passes = e.layout_passes;
    let payload = |id: u32, fit: u8, data: &[u8]| {
        let mut p = id.to_le_bytes().to_vec();
        p.push(fit);
        p.extend((data.len() as u32).to_le_bytes());
        p.extend(data);
        p
    };
    e.flush(
        &BatchBuilder::default()
            .op(25, &payload(1, 1, b"valid"))
            .finish(),
    )
    .unwrap();
    assert_eq!(calls.get(), 1);
    assert_eq!(e.layout_passes, passes);
    e.flush(
        &BatchBuilder::default()
            .op(25, &payload(1, 0, b"valid"))
            .finish(),
    )
    .unwrap();
    assert_eq!(calls.get(), 1);
    assert_eq!(e.node(1).unwrap().background_fit, 0);
    assert!(e
        .flush(
            &BatchBuilder::default()
                .op(25, &payload(1, 1, b"bad"))
                .finish()
        )
        .is_err());
    assert_eq!(&*e.node(1).unwrap().background_image, b"valid");
    assert_eq!(e.node(1).unwrap().background_fit, 0);
    assert!(e
        .flush(
            &BatchBuilder::default()
                .op(25, &payload(2, 1, b"valid"))
                .finish()
        )
        .is_err());
    assert!(e
        .flush(
            &BatchBuilder::default()
                .op(25, &payload(1, 5, b"valid"))
                .finish()
        )
        .is_err());
    e.flush(&BatchBuilder::default().op(25, &payload(1, 1, b"")).finish())
        .unwrap();
    assert!(e.node(1).unwrap().background_image.is_empty());
    assert_eq!(e.layout_passes, passes);
}
