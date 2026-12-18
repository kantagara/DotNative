use super::*;

#[test]
fn radio_boolean_selection_is_validated_transactionally() {
    let mut e = engine();
    let mut initial = BatchBuilder::default();
    initial
        .viewport(320., 600.)
        .create(1, 12)
        .text(1, "System")
        .root(1);
    e.flush(&initial.finish()).unwrap();
    let control = |value: f32| {
        let mut bytes = 1u32.to_le_bytes().to_vec();
        for n in [value, 0., 1.] {
            bytes.extend(n.to_le_bytes());
        }
        bytes.extend([0u8; 12]);
        BatchBuilder::default().op(9, &bytes).finish()
    };
    e.flush(&control(1.)).unwrap();
    assert_eq!(e.node(1).unwrap().control.value, 1.);
    assert!(e.flush(&control(0.5)).is_err());
    assert_eq!(e.node(1).unwrap().control.value, 1.);
    e.flush(&control(0.)).unwrap();
    assert_eq!(e.node(1).unwrap().control.value, 0.);
}
#[test]
fn native_collection_backend_is_validated_and_cannot_change_in_place() {
    let mut e = engine();
    let frame = BatchBuilder::default()
        .viewport(300., 400.)
        .create(1, 4)
        .create(2, 1)
        .children(1, &[2])
        .root(1)
        .op(37, &1u32.to_le_bytes())
        .finish();
    e.flush(&frame).unwrap();
    assert!(e.node(1).unwrap().virtual_list);
    let passes = e.layout_passes;
    e.flush(&BatchBuilder::default().op(37, &1u32.to_le_bytes()).finish())
        .unwrap();
    assert_eq!(passes, e.layout_passes);
    assert!(e
        .flush(&BatchBuilder::default().op(37, &2u32.to_le_bytes()).finish())
        .is_err());
    assert!(!e.node(2).unwrap().virtual_list);
    assert!(e
        .flush(&BatchBuilder::default().children(1, &[]).finish())
        .is_err());
    assert_eq!(e.node(1).unwrap().children, vec![2]);
    let mut plain = engine();
    plain
        .flush(
            &BatchBuilder::default()
                .create(1, 4)
                .create(2, 1)
                .children(1, &[2])
                .root(1)
                .finish(),
        )
        .unwrap();
    assert!(plain
        .flush(&BatchBuilder::default().op(37, &1u32.to_le_bytes()).finish())
        .is_err());
    assert!(!plain.node(1).unwrap().virtual_list);
    let invalid = BatchBuilder::default()
        .create(1, 4)
        .create(2, 2)
        .children(1, &[2])
        .root(1)
        .op(37, &1u32.to_le_bytes())
        .finish();
    assert!(engine().flush(&invalid).is_err());
}
#[test]
fn row_recycling_requires_complete_compatible_inactive_subtrees() {
    let mut e = engine();
    let mut b = BatchBuilder::default();
    b.create(1, 4)
        .create(2, 1)
        .create(10, 1)
        .create(11, 3)
        .children(1, &[2])
        .children(2, &[10])
        .children(10, &[11])
        .root(1)
        .viewport(400., 400.);
    b.op(37, &1u32.to_le_bytes());
    e.flush(&b.finish()).unwrap();
    let previous = e.presentation_nodes();
    let mut b = BatchBuilder::default();
    b.create(20, 1)
        .create(21, 3)
        .children(20, &[21])
        .children(2, &[20])
        .children(10, &[])
        .delete(11)
        .delete(10);
    e.flush(&b.finish()).unwrap();
    let plan = crate::platform::row_recycling::plan(&previous, &e);
    assert_eq!(plan, vec![(10, 20), (11, 21)]);
    crate::events::emit(11, 7, 1., String::new());
    assert!(crate::platform::row_recycling::plan(&previous, &e).is_empty());
    crate::events::emit(11, 7, 0., String::new());
    assert_eq!(crate::platform::row_recycling::plan(&previous, &e), plan);
    let mut incompatible = previous.clone();
    let mut field = (**incompatible.get(&11).unwrap()).clone();
    field.kind = Kind::TextField;
    incompatible.insert(11, std::sync::Arc::new(field));
    assert!(crate::platform::row_recycling::plan(&incompatible, &e).is_empty());
    // A surviving descendant cannot be stolen into another item's subtree.
    let mut overlapping = previous.clone();
    let mut root = (**overlapping.get(&10).unwrap()).clone();
    root.children = vec![21];
    overlapping.insert(10, std::sync::Arc::new(root));
    overlapping.insert(21, previous[&11].clone());
    assert!(crate::platform::row_recycling::plan(&overlapping, &e).is_empty());
    crate::events::retain_bindings(|_| false);
    while crate::events::take_for_test().is_some() {}
}
#[test]
fn gestures_refresh_and_swipe_actions_commit_atomically() {
    fn gestures(id: u32, mask: u8, swipe: u8) -> Vec<u8> {
        let mut p = id.to_le_bytes().to_vec();
        p.extend([mask, 2]);
        p.extend(0.75f32.to_le_bytes());
        p.extend([1, swipe, 1]);
        p
    }
    fn refresh(id: u32, enabled: u8, refreshing: u8, revision: u32) -> Vec<u8> {
        let mut p = id.to_le_bytes().to_vec();
        p.extend([enabled, refreshing]);
        p.extend(revision.to_le_bytes());
        p
    }
    fn swipe(id: u32, titles: &[&str]) -> Vec<u8> {
        let mut p = id.to_le_bytes().to_vec();
        p.extend([0, titles.len() as u8]);
        for title in titles {
            p.extend([1, 255, 0, 0, 255, 255, 255, 255, 255]);
            p.extend((title.len() as u32).to_le_bytes());
            p.extend(title.as_bytes());
        }
        p
    }
    let mut e = engine();
    e.flush(&initial()).unwrap();
    e.flush(
        &BatchBuilder::default()
            .create(4, 4)
            .create(5, 1)
            .children(4, &[5])
            .children(1, &[2, 3, 4])
            .op(60, &gestures(2, 1 | 4 | 32, 3))
            .op(61, &refresh(4, 1, 0, 0))
            .op(62, &swipe(1, &["Delete"]))
            .finish(),
    )
    .unwrap();
    let g = e.node(2).unwrap().gestures;
    assert_eq!(
        (g.mask, g.tap_count, g.pan_axis, g.swipe, g.flags),
        (37, 2, 1, 3, 1)
    );
    assert!(e.node(4).unwrap().refresh.enabled);
    assert_eq!(
        &*e.node(1).unwrap().swipe_actions.trailing[0].title,
        "Delete"
    );
    // Gesture and refresh changes are presentation-only.
    e.flush(
        &BatchBuilder::default()
            .op(61, &refresh(4, 1, 1, 1))
            .finish(),
    )
    .unwrap();
    assert!(e.node(4).unwrap().refresh.refreshing);
    // Rejections leave every earlier command of the batch unapplied.
    for bad in [
        BatchBuilder::default()
            .op(60, &gestures(2, 0, 0))
            .op(61, &refresh(2, 1, 0, 2))
            .finish(),
        BatchBuilder::default()
            .op(60, &gestures(2, 0, 0))
            .op(62, &swipe(4, &["Delete"]))
            .finish(),
        BatchBuilder::default()
            .op(60, &gestures(2, 0, 0))
            .op(60, &gestures(99, 1, 0))
            .finish(),
        BatchBuilder::default()
            .op(60, &gestures(2, 0, 0))
            .op(62, &swipe(1, &["a", "b", "c", "d"]))
            .finish(),
    ] {
        assert!(e.flush(&bad).is_err());
        assert_eq!(e.node(2).unwrap().gestures.mask, 37);
    }
    // Reset to defaults.
    e.flush(
        &BatchBuilder::default()
            .op(60, &gestures(2, 0, 0))
            .op(61, &refresh(4, 0, 0, 2))
            .op(62, &swipe(1, &[]))
            .finish(),
    )
    .unwrap();
    assert_eq!(e.node(2).unwrap().gestures.mask, 0);
    assert!(!e.node(4).unwrap().refresh.enabled);
    assert!(e.node(1).unwrap().swipe_actions.is_empty());
}

#[test]
fn virtual_list_10k_sweep_keeps_layout_and_recycling_bounded() {
    use crate::platform::row_recycling::RowPool;

    const ITEMS: u32 = 10_000;
    const WINDOW: u32 = 16;
    const HEIGHT: f32 = 48.;
    const LAST: u32 = ITEMS - WINDOW;

    // Scroll -> document -> [leading spacer, (row -> label) x WINDOW, trailing spacer].
    // Walk every item, then jump and reverse with both overlapping and disjoint windows.
    let mut e = Engine::new(Box::new(FixtureMeasure));
    let mut pool = RowPool::default();
    let mut rows: Vec<(u32, u32)> = Vec::new();
    let mut next_id = 100_000;
    let starts = (0..=LAST)
        .step_by(8)
        .chain([LAST - 1, 5000, 4999, 5000, 0, LAST, 0]);
    for (step, first) in starts.enumerate() {
        let previous = e.presentation_nodes();
        let mut b = BatchBuilder::default();
        if step == 0 {
            b.viewport(320., WINDOW as f32 * HEIGHT)
                .create(1, 4)
                .create(2, 1)
                .create(3, 1)
                .create(4, 1)
                .children(1, &[2])
                .root(1)
                .op(37, &1u32.to_le_bytes());
        }
        let offset = first as f32 * HEIGHT;
        let after = (LAST - first) as f32 * HEIGHT;
        let revision = step as u32 + 1;
        let mut scroll = 1u32.to_le_bytes().to_vec();
        scroll.extend(revision.to_le_bytes());
        scroll.extend(offset.to_le_bytes());
        scroll.push(1);
        b.op(35, &scroll)
            .op(8, &layout_payload(3, -1., offset, 0))
            .op(8, &layout_payload(4, -1., after, 0));

        // Retain overlapping rows, but always assign fresh IDs on re-entry.
        let window = first..first + WINDOW;
        let old = std::mem::take(&mut rows);
        let mut children = vec![3];
        for item in window.clone() {
            let id = if let Some(&(_, id)) = old.iter().find(|&&(index, _)| index == item) {
                id
            } else {
                let id = next_id;
                next_id += 2;
                b.create(id, 1)
                    .op(8, &layout_payload(id, -1., HEIGHT, 0))
                    .create(id + 1, 2)
                    .text(id + 1, &format!("Item {item}"))
                    .children(id, &[id + 1]);
                id
            };
            rows.push((item, id));
            children.push(id);
        }
        children.push(4);
        b.children(2, &children);
        let mut removed = 0;
        for (item, id) in old {
            if !window.contains(&item) {
                b.children(id, &[]).delete(id + 1).delete(id);
                removed += 2;
            }
        }

        e.flush(&b.finish()).unwrap();
        assert_eq!(e.node_count(), 4 + 2 * WINDOW as usize);
        assert_eq!(e.node(1).unwrap().scroll_position, (revision, offset, true));
        assert_eq!(e.node(2).unwrap().children, children);
        assert_eq!(e.frame(2).unwrap().height, ITEMS as f32 * HEIGHT);
        for &(item, id) in &rows {
            assert_eq!(e.frame(id).unwrap().y, item as f32 * HEIGHT);
            assert_eq!(
                e.node(id + 1).unwrap().text.as_ref(),
                format!("Item {item}")
            );
        }

        let mut delta = e.take_present_delta();
        assert_eq!(delta.full, step == 0, "window {window:?}");
        if step > 0 {
            assert_eq!(delta.created.len(), removed);
            assert_eq!(delta.removed.len(), removed);
            let plan = pool.plan(&previous, &e, &delta);
            assert_eq!(plan.transfers.len(), removed);
            assert_eq!(pool.len(), 0);
            for (from, to) in plan.transfers {
                assert!(delta.removed.remove(&from));
                assert!(delta.created.remove(&to));
            }
        }
    }
}
