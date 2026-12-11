use super::*;

#[test]
fn typography_changes_invalidate_measurement_and_validate_wire() {
    struct FontMeasure;
    impl Measure for FontMeasure {
        fn measure(
            &mut self,
            n: &Node,
            _: Size<Option<f32>>,
            _: Size<AvailableSpace>,
        ) -> Result<Size<f32>> {
            Ok(Size {
                width: 40.,
                height: n.typography.weight as f32 / 10.,
            })
        }
    }
    let mut e = Engine::new(Box::new(FontMeasure));
    e.flush(&initial()).unwrap();
    let before = e.frame(2).unwrap().height;
    e.flush(
        &BatchBuilder::default()
            .op(18, &typography_payload(2, 700))
            .finish(),
    )
    .unwrap();
    assert!(e.frame(2).unwrap().height > before);
    assert_eq!(&*e.node(2).unwrap().typography.family, "Test");
    assert_eq!(e.node(2).unwrap().typography.decoration, 3);
    for weight in [0, 450, 1000] {
        assert!(e
            .flush(
                &BatchBuilder::default()
                    .op(18, &typography_payload(2, weight))
                    .finish()
            )
            .is_err());
        assert_eq!(e.node(2).unwrap().typography.weight, 700);
    }
    let mut invalid = typography_payload(2, 400);
    invalid[21] = 4;
    assert!(parse(&BatchBuilder::default().op(18, &invalid).finish()).is_err());
    for end in 0..30 {
        assert!(parse(
            &BatchBuilder::default()
                .op(18, &typography_payload(2, 400)[..end])
                .finish()
        )
        .is_err());
    }
}
#[test]
fn rich_text_runs_validate_text_and_invalidate_measurement() {
    let mut e = Engine::new(Box::new(FixtureMeasure));
    e.flush(
        &BatchBuilder::default()
            .create(1, 2)
            .text(1, "Ž 🙂")
            .root(1)
            .finish(),
    )
    .unwrap();
    let passes = e.layout_passes;
    let mut p = 1u32.to_le_bytes().to_vec();
    p.extend(1u32.to_le_bytes());
    p.extend(("Ž 🙂".len() as u32).to_le_bytes());
    p.extend("Ž 🙂".as_bytes());
    p.push(1);
    p.extend(30f32.to_le_bytes());
    p.extend([255, 0, 0, 255]);
    p.extend(400u16.to_le_bytes());
    p.extend([0, 0]);
    p.extend(0u32.to_le_bytes());
    e.flush(&BatchBuilder::default().op(28, &p).finish())
        .unwrap();
    assert!(e.layout_passes > passes);
    let n = e.node(1).unwrap();
    assert_eq!(n.run_style(&n.text_runs[0]).style.font_size, 30.);
    assert!(e
        .flush(&BatchBuilder::default().text(1, "different").finish())
        .is_err());
    assert_eq!(&*e.node(1).unwrap().text, "Ž 🙂");
    let mut bad = p.clone();
    bad[12 + "Ž 🙂".len()] = 255;
    assert!(e
        .flush(&BatchBuilder::default().op(28, &bad).finish())
        .is_err());
    let mut clear = 1u32.to_le_bytes().to_vec();
    clear.extend(0u32.to_le_bytes());
    e.flush(
        &BatchBuilder::default()
            .op(28, &clear)
            .text(1, "plain")
            .finish(),
    )
    .unwrap();
    assert!(e.node(1).unwrap().text_runs.is_empty());
}
#[test]
fn text_input_validates_resets_and_rolls_back() {
    let mut engine = Engine::new(Box::new(FixtureMeasure));
    let mut mount = BatchBuilder::default();
    mount.create(1, 1).create(2, 5).children(1, &[2]).root(1);
    mount.op(34, &[2, 0, 0, 0, 1, 2, 0, 4, 4]);
    engine.flush(&mount.finish()).unwrap();
    assert_eq!(engine.node(2).unwrap().text_input.keyboard, 1);
    let tinted = [2, 0, 0, 0, 0, 0, 0, 0, 4, 197, 192, 204, 255];
    engine
        .flush(&BatchBuilder::default().op(34, &tinted).finish())
        .unwrap();
    assert_eq!(
        engine.node(2).unwrap().text_input.placeholder_color,
        Some([197, 192, 204, 255])
    );
    for length in 10..13 {
        assert!(engine
            .flush(&BatchBuilder::default().op(34, &tinted[..length]).finish())
            .is_err());
        assert_eq!(
            engine.node(2).unwrap().text_input.placeholder_color,
            Some([197, 192, 204, 255])
        );
    }
    let reset = [2, 0, 0, 0, 0, 0, 0, 0, 4];
    engine
        .flush(&BatchBuilder::default().op(34, &reset).finish())
        .unwrap();
    assert_eq!(
        engine.node(2).unwrap().text_input,
        protocol::TextInputOptions::default()
    );
    for (offset, value) in [(4, 6), (5, 6), (6, 4), (7, 6), (8, 8), (8, 3)] {
        let mut invalid = reset;
        invalid[offset] = value;
        let mut batch = BatchBuilder::default();
        batch.text(2, "must roll back").op(34, &invalid);
        assert!(engine.flush(&batch.finish()).is_err());
        assert_eq!(&*engine.node(2).unwrap().text, "");
    }
    assert!(engine
        .flush(
            &BatchBuilder::default()
                .op(34, &[1, 0, 0, 0, 0, 0, 0, 0, 4])
                .finish()
        )
        .is_err());
    assert!(engine
        .flush(&BatchBuilder::default().op(34, &reset[..8]).finish())
        .is_err());
    // In-place changes would leave an existing UITextField paired with UITextView properties.
    assert!(engine
        .flush(
            &BatchBuilder::default()
                .op(34, &[2, 0, 0, 0, 0, 0, 0, 0, 6])
                .finish()
        )
        .is_err());
    let mut multiline = BatchBuilder::default();
    multiline
        .create(3, 5)
        .op(34, &[3, 0, 0, 0, 0, 4, 0, 0, 6])
        .children(1, &[3])
        .delete(2);
    engine.flush(&multiline.finish()).unwrap();
    assert!(engine.node(3).unwrap().text_input.multiline());
}
