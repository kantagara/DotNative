use super::*;

pub fn run_virtual_list_smoke() {
    let mtm = MainThreadMarker::new().unwrap();
    let host = FlippedView::make(mtm);
    host.setFrame(CGRect::new(CGPoint::ZERO, CGSize::new(480., 640.)));
    let mut engine = Engine::new(Box::new(NativeMeasurer {
        radio: None,
        field: None,
        toggle: None,
        slider: None,
        multiline: None,
        segments: None,
        mtm,
        labels: Prototypes::default(),
        buttons: Prototypes::default(),
    }));
    let mut registry = Registry {
        picker: None,
        _context: None,
        toolbar: None,
        navigation: HashMap::new(),
        sheets: HashMap::new(),
        host,
        entries: HashMap::new(),
        parked: HashMap::new(),
        pool: Default::default(),
        applied: crate::ids::SharedIdMap::default(),
        frames: HashMap::new(),
        root: 0,
        index: Default::default(),
        dropped_views: Vec::new(),
        mtm,
    };
    let mut checked_measurements = false;
    let mut recycled_nodes = 0;
    crate::platform::virtual_list_smoke::run(|bytes, rows, offset| {
        engine.flush(bytes).unwrap();
        if !checked_measurements {
            crate::platform::virtual_list_smoke::check_measurement_reuse(
                || {
                    Box::new(NativeMeasurer {
                        radio: None,
                        field: None,
                        toggle: None,
                        slider: None,
                        multiline: None,
                        segments: None,
                        mtm,
                        labels: Prototypes::default(),
                        buttons: Prototypes::default(),
                    })
                },
                engine.node(1).unwrap().clone(),
            );
            checked_measurements = true;
        }
        engine.report_layouts().unwrap();
        // Present exactly as the flush does: from the delta since the last sync.
        let delta = engine.take_present_delta();
        registry.update_index(&engine, &delta);
        let recycling = registry.pool.plan(&registry.applied, &engine, &delta);
        let transfers: Vec<_> = recycling
            .transfers
            .iter()
            .map(|(old, new)| {
                let entry = registry.entries.get(old).or(registry.parked.get(old));
                (*new, Retained::as_ptr(&entry.unwrap().view) as usize)
            })
            .collect();
        registry.sync(&engine, &delta, &recycling).unwrap();
        for (new, pointer) in transfers {
            assert_eq!(
                Retained::as_ptr(&registry.entries[&new].view) as usize,
                pointer,
                "row subtree must retain native object identity"
            );
            recycled_nodes += 1;
        }
        let scroll = registry.entries[&1]
            .extra
            .as_ref()
            .unwrap()
            .downcast_ref::<NSScrollView>()
            .unwrap();
        assert!(
            (scroll.contentView().bounds().origin.y - offset as f64).abs() < 1.,
            "AppKit offset"
        );
        if !rows.is_empty() {
            let document = scroll.documentView().unwrap();
            document.scrollPoint(CGPoint::new(0., offset as f64 + 1.));
            scroll.reflectScrolledClipView(&scroll.contentView());
            document.scrollPoint(CGPoint::new(0., offset as f64));
            scroll.reflectScrolledClipView(&scroll.contentView());
        }
        crate::platform::virtual_list_smoke::expect_scroll(
            engine.node(1).unwrap().scroll_position.0,
            offset,
        );
        for id in rows {
            // SAFETY: The receiver is a live NSButton from `registry.entries`; `performClick:`
            //         takes one nullable sender and runs on the main thread.
            unsafe {
                let _: () = msg_send![registry.entries[&(id + 1)].button.as_ref().unwrap(), performClick: std::ptr::null::<objc2::runtime::AnyObject>()];
            }
            assert_eq!(
                crate::events::dotnative_poll_click(),
                id + 1,
                "recycled callback must use current logical item"
            );
        }
        rows.iter()
            .map(|id| {
                let cell = registry.entries[&2].cells.get(*id);
                let row = &registry.entries[id].view;
                // SAFETY: `row` is a live row view held by the registry and `superview` is a plain
                //         getter; main thread only.
                assert_eq!(unsafe { row.superview() }.as_deref(), Some(&**cell));
                assert_eq!(row.frame().origin, CGPoint::ZERO);
                assert_eq!(
                    cell.frame().size.height,
                    engine.frame(*id).unwrap().height as f64
                );
                assert_eq!(cell.subviews().len(), 1);
                Retained::as_ptr(cell) as usize
            })
            .collect()
    });
    assert_eq!(
        registry.entries[&2].view.subviews().len(),
        2,
        "empty list retains only spacers"
    );
    check_revival_across_commits(&mut engine, &mut registry);

    assert!(recycled_nodes >= 20, "complete row trees must be recycled");
    println!("PASS full row subtree recycling and native object identity");
    println!("PASS a row parked commits ago is revived for a new item");
    println!("PASS AppKit virtual cells: reuse, keyed reorder, grow/shrink, jump, empty cleanup");
}

/// A row that left in one commit is parked; a row of its shape that enters
/// commits later takes its views, which then present the new item only.
fn check_revival_across_commits(engine: &mut Engine, registry: &mut Registry) {
    use crate::testing::BatchBuilder;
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
    fn present(engine: &mut Engine, registry: &mut Registry, bytes: &[u8]) {
        engine.flush(bytes).unwrap();
        engine.report_layouts().unwrap();
        let delta = engine.take_present_delta();
        registry.update_index(engine, &delta);
        let recycling = registry.pool.plan(&registry.applied, engine, &delta);
        registry.sync(engine, &delta, &recycling).unwrap();
    }
    let mut b = BatchBuilder::default();
    for id in [300, 302, 304] {
        row(&mut b, id, &format!("item {id}"));
    }
    b.children(2, &[3, 300, 302, 304, 4]);
    present(engine, registry, &b.finish());
    // Rows the scripted scenario parked may still be pooled (and taken above).
    let pooled = registry.parked.len();
    let root = Retained::as_ptr(&registry.entries[&300].view) as usize;
    let leaf = Retained::as_ptr(&registry.entries[&301].view) as usize;
    let mut b = BatchBuilder::default();
    b.children(2, &[3, 302, 304, 4]).children(300, &[]);
    b.delete(301).delete(300);
    present(engine, registry, &b.finish());
    assert!(registry.pool.holds(300) && registry.pool.holds(301));
    assert!(!registry.entries.contains_key(&300) && registry.parked.len() == pooled + 2);
    // SAFETY: plain getter on a live view; main thread only.
    assert!(unsafe { registry.parked[&300].view.superview() }.is_none());
    // A commit in between changes nothing about the parked row.
    let mut b = BatchBuilder::default();
    text_op(&mut b, 303, "changed");
    present(engine, registry, &b.finish());
    assert_eq!(registry.parked.len(), pooled + 2);
    let mut b = BatchBuilder::default();
    row(&mut b, 306, "new item");
    b.children(2, &[3, 302, 304, 306, 4]);
    present(engine, registry, &b.finish());
    assert_eq!(registry.parked.len(), pooled);
    assert_eq!(registry.pool.len(), pooled);
    assert_eq!(
        Retained::as_ptr(&registry.entries[&306].view) as usize,
        root,
        "the parked row view is reused"
    );
    assert_eq!(
        Retained::as_ptr(&registry.entries[&307].view) as usize,
        leaf
    );
    let button = registry.entries[&307].button.as_ref().unwrap();
    assert_eq!(button.attributedTitle().string().to_string(), "new item");
    let cell = registry.entries[&2].cells.get(306);
    // SAFETY: plain getter on a live view; main thread only.
    let superview = unsafe { registry.entries[&306].view.superview() };
    assert_eq!(superview.as_deref(), Some(&**cell));
    // SAFETY: The receiver is a live NSButton; `performClick:` takes one nullable sender.
    unsafe {
        let _: () = msg_send![button, performClick: std::ptr::null::<objc2::runtime::AnyObject>()];
    }
    assert_eq!(
        crate::events::dotnative_poll_click(),
        307,
        "a revived callback must use the new logical item"
    );
}
