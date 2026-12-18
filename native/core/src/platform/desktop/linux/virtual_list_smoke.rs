use super::*;

pub(super) fn run() {
    let mut engine = Engine::new(Box::new(NativeMeasurer::default()));
    let mut registry = Registry::new(gtk::Fixed::new());
    // Real GTK allocations catch requested-vs-natural-size mistakes in Fixed.
    let window = gtk::Window::new();
    window.set_default_size(480, 640);
    window.set_child(Some(&registry.host));
    window.present();
    let mut checked_measurements = false;
    let mut recycled_nodes = 0;
    crate::platform::virtual_list_smoke::run(|bytes, rows, offset| {
        engine.flush(bytes).unwrap();
        if !checked_measurements {
            crate::platform::virtual_list_smoke::check_measurement_reuse(
                || Box::new(NativeMeasurer::default()),
                engine.node(1).unwrap().clone(),
            );
            checked_measurements = true;
        }
        engine.report_layouts().unwrap();
        let delta = engine.take_present_delta();
        let applied = if delta.full {
            registry
                .entries
                .iter()
                .filter_map(|(id, e)| e.applied.as_ref().map(|n| (*id, n.clone())))
                .collect()
        } else {
            registry.snapshot.clone()
        };
        registry.update_indexes(&delta, &engine.presentation_nodes());
        let (previous, rec) = registry.plan_rows(&engine, &delta, applied);
        let transfers: Vec<_> = rec
            .transfers
            .iter()
            .map(|(old, new)| {
                let entry = registry
                    .entries
                    .get(old)
                    .or_else(|| registry.parked.get(old))
                    .unwrap();
                (*new, entry.surface.as_ptr() as usize)
            })
            .collect();
        registry
            .present_planned(
                &engine,
                &delta,
                &engine.presentation_nodes(),
                &previous,
                &rec,
            )
            .unwrap();
        for (new, pointer) in transfers {
            assert_eq!(
                registry.entries[&new].surface.as_ptr() as usize,
                pointer,
                "row subtree must retain native object identity"
            );
            recycled_nodes += 1;
        }
        let adjustment = registry.entries[&1].scroll.as_ref().unwrap().vadjustment();
        // On Wayland the first allocation can arrive well after window.present().
        // Wait for the requested geometry, keeping the assertions below on timeout.
        let deadline = std::time::Instant::now() + std::time::Duration::from_secs(3);
        let context = glib::MainContext::default();
        while std::time::Instant::now() < deadline {
            if !context.iteration(false) {
                if (adjustment.value() - offset as f64).abs() < 1.
                    && (adjustment.page_size() - 320.).abs() < 1.
                    && rows.iter().all(|id| {
                        registry.entries[&2].cells.get(*id).height()
                            == engine.frame(*id).unwrap().height.ceil() as i32
                    })
                {
                    break;
                }
                std::thread::sleep(std::time::Duration::from_millis(1));
            }
        }
        assert!(
            (adjustment.value() - offset as f64).abs() < 1.,
            "GTK offset: {} vs {offset}",
            adjustment.value()
        );
        assert!(
            (adjustment.page_size() - 320.).abs() < 1.,
            "GTK viewport: {}",
            adjustment.page_size()
        );
        if !rows.is_empty() {
            adjustment.set_value(offset as f64 + 1.);
            adjustment.set_value(offset as f64);
        }
        crate::platform::virtual_list_smoke::expect_scroll(
            engine.node(1).unwrap().scroll_position.0,
            offset,
        );
        for id in rows {
            registry.entries[&(id + 1)]
                .control
                .as_ref()
                .unwrap()
                .downcast_ref::<gtk::Button>()
                .unwrap()
                .emit_clicked();
            assert_eq!(
                crate::events::dotnative_poll_click(),
                id + 1,
                "recycled callback must use current logical item"
            );
        }
        rows.iter()
            .map(|id| {
                let cell = registry.entries[&2].cells.get(*id);
                let row = &registry.entries[id].surface;
                assert_eq!(row.parent().as_ref(), Some(cell.upcast_ref()));
                assert_eq!(cell.first_child().as_ref(), Some(row.upcast_ref()));
                assert!(row.next_sibling().is_none());
                assert_eq!(
                    cell.height(),
                    engine.frame(*id).unwrap().height.ceil() as i32
                );
                cell.as_ptr() as usize
            })
            .collect()
    });
    let document = &registry.entries[&2].content;
    assert_eq!(
        document.observe_children().n_items(),
        2,
        "empty list retains only spacers"
    );
    // Departed rows may stay pooled for reuse until a full present, as on
    // macOS; the spacer-only document above shows none is still mounted.
    assert_eq!(registry.parked.len(), registry.pool.len());
    revival(&mut engine, &mut registry);
    window.close();
    assert!(recycled_nodes >= 20, "complete row trees must be recycled");
    println!("PASS full row subtree recycling and native object identity");
    println!("PASS GTK row revival: a row parked commits ago is reused for a new item");
    println!("PASS GTK virtual cells: reuse, keyed reorder, grow/shrink, jump, empty cleanup");
}

/// A row that left in an earlier commit is revived for a new item: the same
/// native views present the new text and no view is created for it.
fn revival(engine: &mut Engine, registry: &mut Registry) {
    use crate::testing::BatchBuilder;
    let label = |registry: &Registry, id: u32| {
        registry.entries[&id]
            .control
            .as_ref()
            .and_then(|c| {
                // Kind 3 is a button whose child is the label.
                c.downcast_ref::<gtk::Label>().cloned().or_else(|| {
                    c.downcast_ref::<gtk::Button>()
                        .and_then(|b| b.child())
                        .and_then(|w| w.downcast::<gtk::Label>().ok())
                })
            })
            .map(|l| l.text().to_string())
    };
    let mut present = |registry: &mut Registry, b: &BatchBuilder| {
        engine.flush(&b.finish()).unwrap();
        engine.report_layouts().unwrap();
        let delta = engine.take_present_delta();
        registry.present_delta(engine, &delta).unwrap();
    };
    fn text_op(b: &mut BatchBuilder, id: u32, text: &str) {
        let mut p = id.to_le_bytes().to_vec();
        p.extend((text.len() as u32).to_le_bytes());
        p.extend(text.as_bytes());
        b.op(2, &p);
    }
    fn row(b: &mut BatchBuilder, id: u32, text: &str) {
        for (node, kind, height) in [(id, 1, 64.), (id + 1, 3, 48.)] {
            let mut p = [node.to_le_bytes().to_vec()].concat();
            for value in [-1f32, height, 0., 0.] {
                p.extend(value.to_le_bytes());
            }
            p.extend([0, 0, 0, 0]);
            b.create(node, kind).op(8, &p);
        }
        text_op(b, id + 1, text);
        b.children(id, &[id + 1]);
    }
    // Reuse the scripted list (id 2, spacers 3 and 4) left by the scenario.
    let mut b = BatchBuilder::default();
    for id in [910, 920] {
        row(&mut b, id, "old");
    }
    b.children(2, &[3, 910, 920, 4]);
    present(registry, &b);
    let pooled = registry.parked.len();
    let (surface, text) = (
        registry.entries[&910].surface.as_ptr() as usize,
        registry.entries[&911].surface.as_ptr() as usize,
    );
    // Row 910 leaves alone: parked, detached, alive.
    let mut b = BatchBuilder::default();
    b.children(2, &[3, 920, 4]).children(910, &[]);
    b.delete(911).delete(910);
    present(registry, &b);
    assert!(registry.parked.contains_key(&910) && registry.parked.contains_key(&911));
    assert!(registry.parked[&910].surface.parent().is_none());
    assert_eq!(registry.parked.len(), registry.pool.len());
    // A commit in between changes nothing about the parked row.
    let mut b = BatchBuilder::default();
    text_op(&mut b, 921, "other");
    present(registry, &b);
    assert_eq!(registry.parked.len(), pooled + 2);
    // A row of its shape arrives: the parked views are reused.
    let mut b = BatchBuilder::default();
    row(&mut b, 930, "new");
    b.children(2, &[3, 920, 930, 4]);
    present(registry, &b);
    assert_eq!(registry.parked.len(), pooled);
    assert_eq!(registry.entries[&930].surface.as_ptr() as usize, surface);
    assert_eq!(registry.entries[&931].surface.as_ptr() as usize, text);
    assert_eq!(label(registry, 931).as_deref(), Some("new"));
    assert!(registry.entries[&930].surface.parent().is_some());
    let mut b = BatchBuilder::default();
    b.children(2, &[3, 4]).children(920, &[]).children(930, &[]);
    b.delete(921).delete(920).delete(931).delete(930);
    present(registry, &b);
    assert_eq!(registry.parked.len(), registry.pool.len());
}
