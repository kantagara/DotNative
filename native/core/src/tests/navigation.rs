use super::*;

#[test]
fn navigation_page_bounds_scroll_without_clipping_content_extent() {
    let mut e = engine();
    let mut control = 1u32.to_le_bytes().to_vec();
    for value in [1f32, 0., 1.] {
        control.extend(value.to_le_bytes());
    }
    control.extend([0u8; 12]);
    let mut batch = BatchBuilder::default();
    batch
        .viewport(320., 600.)
        .create(1, 10)
        .create(2, 11)
        .create(3, 4)
        .create(4, 1);
    let mut children = vec![];
    for id in 5..105 {
        batch.create(id, 2).text(id, "row");
        children.push(id);
    }
    batch
        .children(4, &children)
        .children(3, &[4])
        .children(2, &[3])
        .children(1, &[2])
        .op(9, &control)
        .root(1);
    e.flush(&batch.finish()).unwrap();
    assert_eq!(e.frame(2).unwrap().height, 600.);
    assert_eq!(e.frame(3).unwrap().height, 600.);
    assert_eq!(e.frame(4).unwrap().height, 2000.);
}
#[test]
fn window_background_looks_through_transparent_wrappers() {
    let mut batch = BatchBuilder::default();
    batch
        .viewport(320., 600.)
        .create(1, 1)
        .create(2, 1)
        .create(3, 1)
        .children(2, &[3])
        .children(1, &[2])
        .background(2, [255, 255, 255, 255])
        .background(3, [10, 20, 30, 255])
        .root(1);
    let mut e = engine();
    e.flush(&batch.finish()).unwrap();
    assert_eq!(e.window_background(), [255, 255, 255, 255]);

    let mut transparent = BatchBuilder::default();
    transparent.viewport(320., 600.).create(1, 1).root(1);
    let mut e = engine();
    e.flush(&transparent.finish()).unwrap();
    assert_eq!(e.window_background()[3], 0);
}
#[test]
fn overlay_host_may_wrap_window_navigation() {
    fn navigation_control(id: u32) -> Vec<u8> {
        let mut control = id.to_le_bytes().to_vec();
        for value in [1f32, 0., 1.] {
            control.extend(value.to_le_bytes());
        }
        control.extend([0u8; 12]);
        control
    }
    let mut wrapped = BatchBuilder::default();
    wrapped
        .viewport(320., 600.)
        .create(1, 1)
        .create(2, 10)
        .create(3, 11)
        .create(4, 2)
        .children(3, &[4])
        .children(2, &[3])
        .children(1, &[2])
        .op(9, &navigation_control(2))
        .root(1);
    let mut wrapped_engine = engine();
    wrapped_engine.flush(&wrapped.finish()).unwrap();
    assert_eq!(
        wrapped_engine.window_navigation().unwrap().kind,
        Kind::Navigation
    );

    let mut nested = BatchBuilder::default();
    nested
        .viewport(320., 600.)
        .create(1, 1)
        .create(2, 2)
        .create(3, 10)
        .create(4, 11)
        .create(5, 2)
        .children(4, &[5])
        .children(3, &[4])
        .children(1, &[2, 3])
        .op(9, &navigation_control(3))
        .root(1);
    assert!(engine().flush(&nested.finish()).is_err());
}
#[test]
fn overlay_host_may_wrap_desktop_shell_navigation() {
    let mut control = 3u32.to_le_bytes().to_vec();
    for value in [1f32, 0., 1.] {
        control.extend(value.to_le_bytes());
    }
    control.extend([0u8; 12]);
    let mut sidebar = 2u32.to_le_bytes().to_vec();
    sidebar.extend((-1i32).to_le_bytes());
    sidebar.extend(1u32.to_le_bytes());
    sidebar.extend(260f32.to_le_bytes());
    sidebar.extend([0u8; 12]);
    let mut e = engine();
    e.flush(
        &BatchBuilder::default()
            .viewport(800., 600.)
            .create(1, 1)
            .create(2, 15)
            .create(3, 10)
            .create(4, 11)
            .children(3, &[4])
            .children(2, &[3])
            .children(1, &[2])
            .padding(2, 20.)
            .op(9, &control)
            .op(33, &sidebar)
            .root(1)
            .finish(),
    )
    .unwrap();
    assert_eq!(e.node(3).unwrap().kind, Kind::Navigation);
    // The shell's reserved pane is outside the page viewport even when wrapped.
    assert_eq!(e.frame(4).unwrap().width, 760.);
}
#[test]
fn navigation_pages_overlap_at_the_navigation_origin() {
    let mut control = 1u32.to_le_bytes().to_vec();
    for value in [2f32, 0., 2.] {
        control.extend(value.to_le_bytes());
    }
    control.extend([0u8; 12]);
    let mut e = engine();
    e.flush(
        &BatchBuilder::default()
            .viewport(320., 600.)
            .create(1, 10)
            .create(2, 11)
            .create(3, 11)
            .children(1, &[2, 3])
            .op(9, &control)
            .root(1)
            .finish(),
    )
    .unwrap();
    for _ in 0..3 {
        assert_eq!(e.frame(2).unwrap(), e.frame(3).unwrap());
        assert_eq!(e.frame(2).unwrap().x, 0.);
        assert_eq!(e.frame(2).unwrap().y, 0.);
        e.flush(&BatchBuilder::default().viewport(600., 320.).finish())
            .unwrap();
    }
}
#[test]
fn desktop_shell_keeps_navigation_pages_inside_its_content_viewport() {
    let mut control = 2u32.to_le_bytes().to_vec();
    for value in [2f32, 0., 2.] {
        control.extend(value.to_le_bytes());
    }
    control.extend([0u8; 12]);
    let mut sidebar = 1u32.to_le_bytes().to_vec();
    sidebar.extend((-1i32).to_le_bytes());
    sidebar.extend(1u32.to_le_bytes());
    sidebar.extend(260f32.to_le_bytes());
    sidebar.extend([0u8; 12]); // no items, system theme, empty title
    let mut e = engine();
    e.flush(
        &BatchBuilder::default()
            .viewport(800., 600.)
            .create(1, 15)
            .create(2, 10)
            .create(3, 11)
            .create(4, 11)
            .children(1, &[2])
            .children(2, &[3, 4])
            .padding(1, 20.)
            .op(9, &control)
            .op(33, &sidebar)
            .root(1)
            .finish(),
    )
    .unwrap();
    for (padding, width, height) in [(20., 760., 560.), (40., 720., 520.), (0., 800., 600.)] {
        e.flush(&BatchBuilder::default().padding(1, padding).finish())
            .unwrap();
        let host = e.frame(2).unwrap();
        assert_eq!(
            (host.x, host.y, host.width, host.height),
            (padding, padding, width, height)
        );
        for id in [3, 4] {
            let page = e.frame(id).unwrap();
            assert_eq!(
                (page.x, page.y, page.width, page.height),
                (0., 0., width, height - 54.)
            );
        }
    }
}
#[test]
fn navigation_transition_is_validated_transactionally_without_layout() {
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
            .children(1, &[2])
            .op(9, &control)
            .root(1)
            .finish(),
    )
    .unwrap();
    let passes = e.layout_passes;
    let transition = |id: u32, kind: u8, duration: f32, easing: u8| {
        let mut bytes = id.to_le_bytes().to_vec();
        bytes.push(kind);
        bytes.extend(duration.to_le_bytes());
        bytes.push(easing);
        BatchBuilder::default().op(31, &bytes).finish()
    };
    e.flush(&transition(1, 2, 0.24, 2)).unwrap();
    assert_eq!(e.node(1).unwrap().navigation_transition, 2);
    assert_eq!(e.node(1).unwrap().navigation_duration, 0.24);
    assert_eq!(e.node(1).unwrap().navigation_easing, 2);
    assert_eq!(e.layout_passes, passes);
    for invalid in [
        transition(1, 4, 0.24, 2),
        transition(1, 2, 0., 2),
        transition(1, 2, 0.24, 4),
        transition(2, 2, 0.24, 2),
    ] {
        assert!(e.flush(&invalid).is_err());
        assert_eq!(e.node(1).unwrap().navigation_duration, 0.24);
    }
}
#[test]
fn bottom_navigation_validates_wire_and_rolls_back_invalid_updates() {
    fn payload(selected: u32, count: u32, icon: u32) -> Vec<u8> {
        let mut p = 2u32.to_le_bytes().to_vec();
        p.extend(selected.to_le_bytes());
        p.extend(count.to_le_bytes());
        for label in ["Home", "Profil 🙂"] {
            p.extend(icon.to_le_bytes());
            p.extend((label.len() as u32).to_le_bytes());
            p.extend(label.as_bytes());
        }
        p
    }
    let mut e = engine();
    let good = payload(0, 2, 0);
    e.flush(
        &BatchBuilder::default()
            .viewport(200., 300.)
            .create(1, 1)
            .create(2, 14)
            .op(32, &good)
            .children(1, &[2])
            .root(1)
            .finish(),
    )
    .unwrap();
    assert_eq!(
        e.node(2).unwrap().bottom_navigation.items[1].1.as_ref(),
        "Profil 🙂"
    );
    for bad in [
        payload(2, 2, 0),
        payload(0, 6, 0),
        payload(0, 2, 5),
        good[..good.len() - 1].to_vec(),
    ] {
        assert!(e
            .flush(&BatchBuilder::default().op(32, &bad).finish())
            .is_err());
        assert_eq!(e.node(2).unwrap().bottom_navigation.selected, 0);
    }
    e.flush(&BatchBuilder::default().op(32, &payload(1, 2, 0)).finish())
        .unwrap();
    assert_eq!(e.node(2).unwrap().bottom_navigation.selected, 1);
    e.flush(&BatchBuilder::default().op(27, &[2, 0, 0, 0, 0]).finish())
        .unwrap();
    assert!(!e.node(2).unwrap().enabled);
    e.flush(&BatchBuilder::default().op(27, &[2, 0, 0, 0, 1]).finish())
        .unwrap();
    assert!(e.node(2).unwrap().enabled);
    assert!(e
        .flush(&BatchBuilder::default().create(3, 14).finish())
        .is_err());
    assert!(e.node(3).is_none());
    let mut wrong = payload(0, 2, 0);
    wrong[..4].copy_from_slice(&1u32.to_le_bytes());
    assert!(e
        .flush(&BatchBuilder::default().op(32, &wrong).finish())
        .is_err());
}
#[test]
fn bottom_safe_area_is_reserved_once_and_owned_by_native_tabs() {
    struct InsetMeasure;
    impl Measure for InsetMeasure {
        fn bottom_safe_area(&self) -> f32 {
            34.
        }
        fn measure(
            &mut self,
            node: &Node,
            known: Size<Option<f32>>,
            available: Size<AvailableSpace>,
        ) -> Result<Size<f32>> {
            FixtureMeasure.measure(node, known, available)
        }
    }
    let mut e = Engine::new(Box::new(InsetMeasure));
    e.flush(
        &BatchBuilder::default()
            .viewport(402., 812.)
            .create(1, 1)
            .create(3, 1)
            .children(1, &[3])
            .root(1)
            .finish(),
    )
    .unwrap();
    assert_eq!(e.frame(1).unwrap().height, 778.);
    let mut tabs = Vec::new();
    for value in [4u32, 0, 2, 0, 1] {
        tabs.extend(value.to_le_bytes());
    }
    tabs.push(b'A');
    tabs.extend(1u32.to_le_bytes());
    tabs.extend(1u32.to_le_bytes());
    tabs.push(b'B');
    e.flush(
        &BatchBuilder::default()
            .create(4, 14)
            .op(32, &tabs)
            .children(3, &[4])
            .finish(),
    )
    .unwrap();
    assert_eq!(e.frame(1).unwrap().height, 812.);
    e.flush(&BatchBuilder::default().children(3, &[]).delete(4).finish())
        .unwrap();
    assert_eq!(e.frame(1).unwrap().height, 778.);
}
#[test]
fn desktop_sidebar_validates_configuration_and_rolls_back() {
    fn sidebar(selected: i32, width: f32) -> Vec<u8> {
        let mut p = 1u32.to_le_bytes().to_vec();
        p.extend(selected.to_le_bytes());
        p.extend(1u32.to_le_bytes());
        p.extend(width.to_le_bytes());
        p.extend(1u32.to_le_bytes());
        p.extend(0u32.to_le_bytes());
        for text in ["Navigation", "Home", "⌂"] {
            p.extend((text.len() as u32).to_le_bytes());
            p.extend(text.as_bytes());
        }
        p
    }
    let mut e = engine();
    let initial = BatchBuilder::default()
        .viewport(800., 600.)
        .create(1, 15)
        .create(2, 1)
        .children(1, &[2])
        .op(33, &sidebar(0, 260.))
        .root(1)
        .finish();
    e.flush(&initial).unwrap();
    let mut invalid_theme = sidebar(0, 260.);
    invalid_theme[20..24].copy_from_slice(&3u32.to_le_bytes());
    for packet in [
        invalid_theme,
        sidebar(1, 260.),
        sidebar(-2, 260.),
        sidebar(0, f32::NAN),
        sidebar(0, 179.),
    ] {
        assert!(e
            .flush(&BatchBuilder::default().op(33, &packet).finish())
            .is_err());
        assert_eq!(e.node(1).unwrap().desktop_navigation.width, 260.);
        assert_eq!(e.node(1).unwrap().desktop_navigation.selected, 0);
    }
    assert!(e
        .flush(&BatchBuilder::default().children(1, &[]).delete(2).finish())
        .is_err());
    assert!(e.node(2).is_some());
    assert!(e
        .flush(&BatchBuilder::default().op(33, &sidebar(-1, 300.)).finish())
        .is_ok());
}
