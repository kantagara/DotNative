use super::*;

fn control(depth: u32, pages: u32) -> Vec<u8> {
    let mut control = 1u32.to_le_bytes().to_vec();
    for value in [depth as f32, 0., pages as f32] {
        control.extend(value.to_le_bytes());
    }
    control.extend([0u8; 12]);
    control
}

fn modal(id: u32, style: u8, flags: u8, selected: u8, detents: &[(u8, f32)]) -> Vec<u8> {
    let mut p = id.to_le_bytes().to_vec();
    p.extend([style, flags, selected, detents.len() as u8]);
    for (kind, value) in detents {
        p.push(*kind);
        p.extend(value.to_le_bytes());
    }
    p
}

const SHEET: u8 = protocol::ModalOptions::GRABBER
    | protocol::ModalOptions::DISMISS_ON_DRAG
    | protocol::ModalOptions::ANIMATED
    | protocol::ModalOptions::PRESENTED;

/// Navigation(1) -> Page(2) -> [Content(3), Modal(4) -> Sheet content(5)].
fn presented() -> Engine {
    let mut e = engine();
    e.flush(
        &BatchBuilder::default()
            .viewport(320., 600.)
            .create(1, 10)
            .create(2, 11)
            .create(3, 1)
            .create(4, 17)
            .create(5, 1)
            .op(55, &modal(4, 1, SHEET, 0, &[(0, 0.), (1, 0.), (2, 240.)]))
            .children(4, &[5])
            .children(2, &[3, 4])
            .children(1, &[2])
            .op(9, &control(1, 1))
            .root(1)
            .finish(),
    )
    .unwrap();
    e
}

#[test]
fn modal_host_fills_the_window_viewport_above_its_owner() {
    let mut e = presented();
    let node = e.node(4).unwrap();
    assert_eq!(node.kind, Kind::ModalHost);
    assert_eq!(node.modal.style, 1);
    assert!(node.modal.presented() && node.modal.has(protocol::ModalOptions::GRABBER));
    assert_eq!(node.modal.detents, vec![(0, 0.), (1, 0.), (2, 240.)]);
    let frame = e.frame(4).unwrap();
    assert_eq!(
        (frame.x, frame.y, frame.width, frame.height),
        (0., 0., 320., 600.)
    );
    // The owner's flow ignores the absolutely positioned host.
    assert_eq!(e.frame(3).unwrap().y, 0.);
    e.flush(&BatchBuilder::default().viewport(600., 320.).finish())
        .unwrap();
    let frame = e.frame(4).unwrap();
    assert_eq!((frame.width, frame.height), (600., 320.));
    // Presentation-only updates (dismissal, detents) never run layout.
    let passes = e.layout_passes;
    let dismissed = SHEET & !protocol::ModalOptions::PRESENTED;
    e.flush(
        &BatchBuilder::default()
            .op(55, &modal(4, 1, dismissed, 1, &[(0, 0.), (1, 0.)]))
            .finish(),
    )
    .unwrap();
    assert_eq!(e.layout_passes, passes);
    assert!(!e.node(4).unwrap().modal.presented());
    assert_eq!(e.node(4).unwrap().modal.selected, 1);
    e.flush(
        &BatchBuilder::default()
            .op(55, &modal(4, 0, 24, 0, &[]))
            .finish(),
    )
    .unwrap();
    assert_eq!(e.node(4).unwrap().modal.style, 0);
}

#[test]
fn malformed_modal_options_are_rejected_transactionally() {
    let mut e = presented();
    let before = e.node(4).unwrap().modal.clone();
    let mut trailing = modal(4, 1, SHEET, 0, &[(1, 0.)]);
    trailing.push(0);
    let mut truncated = modal(4, 1, SHEET, 0, &[(1, 0.)]);
    truncated.pop();
    for invalid in [
        modal(4, 2, SHEET, 0, &[(1, 0.)]),
        modal(4, 1, 32, 0, &[(1, 0.)]),
        modal(4, 1, SHEET, 0, &[]),
        modal(4, 1, SHEET, 1, &[(1, 0.)]),
        modal(4, 0, SHEET, 0, &[(1, 0.)]),
        modal(4, 0, SHEET, 1, &[]),
        modal(4, 1, SHEET, 0, &[(3, 0.)]),
        modal(4, 1, SHEET, 0, &[(0, 1.)]),
        modal(4, 1, SHEET, 0, &[(2, 0.)]),
        modal(4, 1, SHEET, 0, &[(2, -5.)]),
        modal(4, 1, SHEET, 0, &[(2, f32::NAN)]),
        modal(4, 1, SHEET, 0, &[(2, 200_000.)]),
        modal(4, 1, SHEET, 0, &[(1, 0.); 9]),
        modal(3, 1, SHEET, 0, &[(1, 0.)]),
        trailing,
        truncated,
    ] {
        let batch = BatchBuilder::default()
            .text(5, "")
            .op(55, &invalid)
            .viewport(10., 10.)
            .finish();
        assert!(e.flush(&batch).is_err(), "accepted {invalid:?}");
        assert_eq!(e.node(4).unwrap().modal, before);
        assert_eq!(e.frame(4).unwrap().width, 320.);
    }
}

#[test]
fn modal_host_tree_rules_are_validated() {
    let mut e = presented();
    // Exactly one content child.
    assert!(e
        .flush(
            &BatchBuilder::default()
                .create(6, 1)
                .children(4, &[5, 6])
                .finish()
        )
        .is_err());
    assert!(e
        .flush(&BatchBuilder::default().children(4, &[]).finish())
        .is_err());
    assert_eq!(e.node(4).unwrap().children, vec![5]);
    // Never the window root.
    let mut root = engine();
    assert!(root
        .flush(
            &BatchBuilder::default()
                .viewport(100., 100.)
                .create(1, 17)
                .create(2, 1)
                .op(55, &modal(1, 0, SHEET, 0, &[]))
                .children(1, &[2])
                .root(1)
                .finish(),
        )
        .is_err());
    assert_eq!(root.root(), 0);
    // A second host on the same owner, and one nested in modal content.
    e.flush(
        &BatchBuilder::default()
            .create(7, 17)
            .create(8, 1)
            .op(55, &modal(7, 1, SHEET, 0, &[(1, 0.)]))
            .children(7, &[8])
            .children(2, &[3, 4, 7])
            .finish(),
    )
    .unwrap();
    // Without options a host defaults to a dismissed full-screen modal.
    e.flush(
        &BatchBuilder::default()
            .create(9, 17)
            .create(10, 1)
            .children(9, &[10])
            .children(5, &[9])
            .finish(),
    )
    .unwrap();
    assert_eq!(e.node(9).unwrap().modal.style, 0);
    assert!(!e.node(9).unwrap().modal.presented());
    // Dismissed hosts are deleted in postorder like any other subtree.
    e.flush(
        &BatchBuilder::default()
            .children(2, &[3])
            .delete(10)
            .delete(9)
            .delete(5)
            .delete(4)
            .delete(8)
            .delete(7)
            .finish(),
    )
    .unwrap();
    assert!(e.node(4).is_none() && e.node(7).is_none());
}

#[test]
fn back_interception_is_navigation_only_and_presentation_only() {
    let mut e = presented();
    let passes = e.layout_passes;
    let intercept = |id: u32, value: u8| {
        let mut p = id.to_le_bytes().to_vec();
        p.push(value);
        BatchBuilder::default().op(56, &p).finish()
    };
    e.flush(&intercept(1, 1)).unwrap();
    assert!(e.node(1).unwrap().back_intercept);
    assert_eq!(e.layout_passes, passes);
    for invalid in [intercept(2, 0), intercept(1, 2), intercept(99, 0)] {
        assert!(e.flush(&invalid).is_err());
        assert!(e.node(1).unwrap().back_intercept);
    }
    let mut long = 1u32.to_le_bytes().to_vec();
    long.extend([0u8, 0]);
    assert!(e
        .flush(&BatchBuilder::default().op(56, &long).finish())
        .is_err());
    e.flush(&intercept(1, 0)).unwrap();
    assert!(!e.node(1).unwrap().back_intercept);
}

#[test]
fn modal_and_back_events_survive_queue_overflow() {
    while crate::events::take_for_test().is_some() {}
    for kind in [35u32, 36, 37, 38] {
        crate::events::emit(7, kind, 1., String::new());
    }
    // Detent changes coalesce per modal host.
    crate::events::emit(7, 39, 0., String::new());
    crate::events::emit(7, 39, 2., String::new());
    for index in 0..1100 {
        crate::events::emit(100 + index, 3, 0., String::new());
    }
    let mut kinds = vec![];
    while let Some((_, kind, value, _)) = crate::events::take_for_test() {
        if kind != 3 {
            kinds.push((kind, value));
        }
    }
    assert_eq!(&kinds[..4], &[(35, 1.), (36, 1.), (37, 1.), (38, 1.)]);
    assert!(!kinds.contains(&(39, 0.)));
}
