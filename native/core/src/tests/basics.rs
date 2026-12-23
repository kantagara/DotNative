use super::*;

#[test]
fn layout_reorder_text_invalidation_and_resize() {
    let mut e = engine();
    e.flush(&initial()).unwrap();
    assert_eq!(
        e.frame(1).unwrap(),
        Frame {
            x: 0.,
            y: 0.,
            width: 200.,
            height: 300.
        }
    );
    assert_eq!(
        e.frame(2).unwrap(),
        Frame {
            x: 10.,
            y: 10.,
            width: 180.,
            height: 20.
        }
    );
    assert_eq!(e.frame(3).unwrap().y, 30.);
    assert_eq!(&*e.node(2).unwrap().text, "é\0🙂");
    e.flush(
        &BatchBuilder::default()
            .children(1, &[3, 2])
            .text(3, "tall")
            .viewport(250., 300.)
            .finish(),
    )
    .unwrap();
    assert_eq!(e.frame(2).unwrap().y, 50.);
    assert_eq!(e.frame(2).unwrap().width, 230.);
    e.flush(&BatchBuilder::default().padding(1, 0.).finish())
        .unwrap();
    assert_eq!(e.frame(3).unwrap().y, 0.);
}
#[test]
fn padding_on_leaves_is_applied_once() {
    let mut e = engine();
    e.flush(&initial()).unwrap();
    e.flush(&BatchBuilder::default().padding(2, 5.).finish())
        .unwrap();
    assert_eq!(e.frame(2).unwrap().height, 30.);
    assert_eq!(e.frame(3).unwrap().y, 40.);
}
#[test]
fn replace_subtree_and_delete_postorder() {
    let mut e = engine();
    e.flush(&initial()).unwrap();
    e.flush(
        &BatchBuilder::default()
            .create(4, 1)
            .create(5, 1)
            .children(4, &[5])
            .root(4)
            .delete(2)
            .delete(3)
            .delete(1)
            .finish(),
    )
    .unwrap();
    assert_eq!(e.node_count(), 2);
    e.flush(&BatchBuilder::default().root(0).delete(5).delete(4).finish())
        .unwrap();
    assert_eq!(e.node_count(), 0);
    assert!(e
        .flush(&BatchBuilder::default().create(1, 1).root(1).finish())
        .is_err());
}
#[test]
fn missing_native_measurement_is_explicit_and_atomic() {
    let mut e = Engine::new(Box::new(RequireNativeMeasure));
    assert!(matches!(e.flush(&initial()), Err(Error::Measurement(_))));
    assert_eq!(e.node_count(), 0);
}
#[test]
fn input_is_owned_after_flush() {
    let mut e = engine();
    let mut bytes = initial();
    e.flush(&bytes).unwrap();
    bytes.fill(0);
    assert_eq!(&*e.node(2).unwrap().text, "é\0🙂");
}
#[test]
fn staging_cache_survives_measurement_failure_and_structural_changes() {
    struct FailingMeasure;
    impl Measure for FailingMeasure {
        fn measure(
            &mut self,
            node: &Node,
            known: Size<Option<f32>>,
            available: Size<AvailableSpace>,
        ) -> Result<Size<f32>> {
            if node.text.as_ref() == "fail" {
                return Err(Error::Measurement("injected failure"));
            }
            FixtureMeasure.measure(node, known, available)
        }
    }
    let mut e = Engine::new(Box::new(FailingMeasure));
    e.flush(&initial()).unwrap();
    // Repeatedly revisit both cached generations, including reverting text.
    for text in ["tall", "short", "tall", "short", "tall"] {
        e.flush(&BatchBuilder::default().text(2, text).finish())
            .unwrap();
        assert_eq!(
            e.frame(2).unwrap().height,
            if text == "tall" { 40. } else { 20. }
        );
    }
    let before = e.frame(2).unwrap();
    assert!(e
        .flush(
            &BatchBuilder::default()
                .create(4, 2)
                .text(4, "fail")
                .children(1, &[4, 3])
                .delete(2)
                .finish()
        )
        .is_err());
    assert_eq!(e.frame(2).unwrap(), before);
    assert!(e.node(4).is_none());
    assert_eq!(e.node(1).unwrap().children, vec![2, 3]);
    // Rejected IDs and deletes must not leak into the next transaction.
    e.flush(
        &BatchBuilder::default()
            .create(4, 2)
            .text(4, "tall")
            .children(1, &[4, 3])
            .delete(2)
            .finish(),
    )
    .unwrap();
    for _ in 0..4 {
        e.flush(
            &BatchBuilder::default()
                .children(1, &[3, 4])
                .text(4, "short")
                .finish(),
        )
        .unwrap();
        assert_eq!(e.frame(4).unwrap().y, 30.);
        assert_eq!(e.frame(4).unwrap().height, 20.);
        e.flush(
            &BatchBuilder::default()
                .children(1, &[4, 3])
                .text(4, "tall")
                .finish(),
        )
        .unwrap();
        assert_eq!(e.frame(3).unwrap().y, 50.);
    }
    e.flush(
        &BatchBuilder::default()
            .root(0)
            .delete(4)
            .delete(3)
            .delete(1)
            .finish(),
    )
    .unwrap();
    e.flush(&BatchBuilder::default().create(5, 1).root(5).finish())
        .unwrap();
    e.flush(&BatchBuilder::default().viewport(123., 234.).finish())
        .unwrap();
    assert_eq!(e.frame(5).unwrap().width, 123.);
}
#[test]
fn unchanged_nodes_share_storage_across_flushes() {
    let mut e = engine();
    e.flush(&initial()).unwrap();
    let unchanged = e.node(3).unwrap() as *const Node;
    for text in ["one", "two", "three", "four"] {
        e.flush(&BatchBuilder::default().text(2, text).finish())
            .unwrap();
        assert_eq!(unchanged, e.node(3).unwrap() as *const Node);
    }
}
#[test]
fn presentation_commits_skip_layout_and_preserve_staging_generations() {
    let control = |id: u32, value: f32, placeholder: &str| {
        let mut payload = id.to_le_bytes().to_vec();
        for value in [value, 0., 1.] {
            payload.extend(value.to_le_bytes());
        }
        payload.extend(0u32.to_le_bytes());
        payload.extend(0u32.to_le_bytes());
        payload.extend((placeholder.len() as u32).to_le_bytes());
        payload.extend(placeholder.as_bytes());
        payload
    };
    let mut e = engine();
    e.flush(
        &BatchBuilder::default()
            .viewport(320., 600.)
            .create(1, 1)
            .create(2, 6)
            .create(3, 7)
            .create(4, 5)
            .children(1, &[2, 3, 4])
            .root(1)
            .finish(),
    )
    .unwrap();
    let before = e.frame(4).unwrap();
    let passes = e.layout_passes;
    for value in [0.25, 0.5, 0.75] {
        e.flush(
            &BatchBuilder::default()
                .op(9, &control(2, 1., ""))
                .op(9, &control(3, value, ""))
                .finish(),
        )
        .unwrap();
    }
    assert_eq!(e.layout_passes, passes);
    assert_eq!(e.frame(4).unwrap(), before);
    assert_eq!(e.node(3).unwrap().control.value, 0.75);

    // The spare still describes its original generation. Subsequent changes
    // must catch up, including nodes introduced before the skipped batches.
    e.flush(
        &BatchBuilder::default()
            .op(9, &control(4, 0., "hint"))
            .finish(),
    )
    .unwrap();
    assert_eq!(e.layout_passes, passes + 1);
    e.flush(&BatchBuilder::default().text(4, "tall").finish())
        .unwrap();
    assert_eq!(e.frame(4).unwrap().height, 40.);
    assert_eq!(e.node(3).unwrap().control.value, 0.75);
    let passes = e.layout_passes;
    assert!(e
        .flush(&BatchBuilder::default().op(9, &control(1, 0., "")).finish())
        .is_err());
    assert_eq!(e.layout_passes, passes);
    assert_eq!(e.frame(4).unwrap().height, 40.);
}
#[test]
fn scroll_requests_validate_atomically_without_layout() {
    let mut engine = Engine::new(Box::new(FixtureMeasure));
    let mut mount = BatchBuilder::default();
    mount.create(1, 4).create(2, 1).children(1, &[2]).root(1);
    engine.flush(&mount.finish()).unwrap();
    let mut request = 1u32.to_le_bytes().to_vec();
    request.extend(3u32.to_le_bytes());
    request.extend(120f32.to_le_bytes());
    request.push(1);
    engine
        .flush(&BatchBuilder::default().op(35, &request).finish())
        .unwrap();
    assert_eq!(engine.node(1).unwrap().scroll_position, (3, 120., true));
    let mut invalid = request.clone();
    invalid[12] = 2;
    assert!(engine
        .flush(&BatchBuilder::default().op(35, &invalid).finish())
        .is_err());
    invalid = request.clone();
    invalid[8..12].copy_from_slice(&f32::NAN.to_le_bytes());
    assert!(engine
        .flush(&BatchBuilder::default().op(35, &invalid).finish())
        .is_err());
    invalid = request.clone();
    invalid[..4].copy_from_slice(&2u32.to_le_bytes());
    assert!(engine
        .flush(&BatchBuilder::default().op(35, &invalid).finish())
        .is_err());
    assert!(engine
        .flush(&BatchBuilder::default().op(35, &request[..12]).finish())
        .is_err());
    assert_eq!(engine.node(1).unwrap().scroll_position, (3, 120., true));
}
#[test]
fn scroll_anchors_belong_to_virtual_lists_and_validate_atomically() {
    let mut engine = Engine::new(Box::new(FixtureMeasure));
    let mut mount = BatchBuilder::default();
    mount
        .create(1, 4)
        .create(2, 1)
        .op(37, &1u32.to_le_bytes())
        .children(1, &[2])
        .root(1);
    engine.flush(&mount.finish()).unwrap();
    assert!(engine.node(1).unwrap().scroll_anchor.is_none());
    let mut anchor = 1u32.to_le_bytes().to_vec();
    anchor.extend(3u32.to_le_bytes());
    anchor.extend((-56f32).to_le_bytes());
    anchor.extend(40f32.to_le_bytes());
    anchor.push(1);
    let passes = engine.layout_passes;
    engine
        .flush(&BatchBuilder::default().op(42, &anchor).finish())
        .unwrap();
    assert_eq!(engine.layout_passes, passes);
    let applied = engine.node(1).unwrap().scroll_anchor.unwrap();
    assert_eq!(
        (applied.jump, applied.shift, applied.tolerance, applied.end),
        (3, -56., 40., true)
    );
    let mut reject = |bytes: &[u8]| {
        assert!(engine
            .flush(&BatchBuilder::default().op(42, bytes).finish())
            .is_err());
    };
    reject(&anchor[..16]);
    let mut invalid = anchor.clone();
    invalid[16] = 2;
    reject(&invalid);
    invalid = anchor.clone();
    invalid[8..12].copy_from_slice(&f32::NAN.to_le_bytes());
    reject(&invalid);
    invalid = anchor.clone();
    invalid[..4].copy_from_slice(&2u32.to_le_bytes());
    reject(&invalid);
    assert_eq!(engine.node(1).unwrap().scroll_anchor, Some(applied));
}
#[test]
fn measured_layout_tracks_content_width_revision_and_failed_batches() {
    fn poll() -> Vec<u8> {
        // Tests run on worker threads; avoid the FFI entry point's process UI-thread binding.
        let Some((id, kind, value, text)) = crate::events::take_for_test() else {
            return vec![];
        };
        let mut bytes = id.to_le_bytes().to_vec();
        bytes.extend(kind.to_le_bytes());
        bytes.extend(value.to_le_bytes());
        bytes.extend((text.len() as u32).to_le_bytes());
        bytes.extend(text.as_bytes());
        bytes
    }
    while !poll().is_empty() {}
    let mut e = engine();
    e.flush(&initial()).unwrap();
    let observe = |revision: u32| [2u32.to_le_bytes(), revision.to_le_bytes()].concat();
    let passes = e.layout_passes;
    e.flush(&BatchBuilder::default().op(36, &observe(7)).finish())
        .unwrap();
    assert_eq!(e.layout_passes, passes);
    e.report_layouts().unwrap();
    let event = poll();
    assert_eq!(u32::from_le_bytes(event[4..8].try_into().unwrap()), 11);
    assert_eq!(f32::from_le_bytes(event[8..12].try_into().unwrap()), 20.);
    assert_eq!(std::str::from_utf8(&event[16..]).unwrap(), "7:180");
    e.report_layouts().unwrap();
    assert!(poll().is_empty());
    e.flush(&BatchBuilder::default().text(2, "tall").finish())
        .unwrap();
    e.report_layouts().unwrap();
    assert_eq!(f32::from_le_bytes(poll()[8..12].try_into().unwrap()), 40.);
    e.flush(&BatchBuilder::default().viewport(100., 300.).finish())
        .unwrap();
    e.report_layouts().unwrap();
    assert_eq!(std::str::from_utf8(&poll()[16..]).unwrap(), "7:80");
    assert!(e
        .flush(
            &BatchBuilder::default()
                .op(36, &observe(8))
                .delete(99)
                .finish()
        )
        .is_err());
    e.report_layouts().unwrap();
    assert!(poll().is_empty());
    e.flush(&BatchBuilder::default().op(36, &observe(8)).finish())
        .unwrap();
    e.report_layouts().unwrap();
    assert_eq!(std::str::from_utf8(&poll()[16..]).unwrap(), "8:80");
    e.flush(&BatchBuilder::default().op(36, &observe(0)).finish())
        .unwrap();
    e.report_layouts().unwrap();
    assert!(poll().is_empty());
}
