use super::*;

pub(super) fn extended_layout_payload(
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
pub(super) fn behavior_payload(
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
pub(super) fn advanced_payload(id: u32, grid: bool, flow: u8) -> Vec<u8> {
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

/// Greedy fixed-advance text: `natural` wide on one line, 20 high per line.
pub(super) struct WrappingMeasure {
    pub(super) width_only: bool,
}
impl Measure for WrappingMeasure {
    fn width_only_text_measurement(&self) -> bool {
        self.width_only
    }
    fn measure(
        &mut self,
        node: &Node,
        known: Size<Option<f32>>,
        available: Size<AvailableSpace>,
    ) -> Result<Size<f32>> {
        let natural = node.text.len() as f32 * 10.;
        let limit = known.width.unwrap_or(match available.width {
            AvailableSpace::Definite(width) => width,
            AvailableSpace::MinContent => 10.,
            AvailableSpace::MaxContent => f32::INFINITY,
        });
        let lines = (natural / limit.max(10.)).ceil().max(1.);
        Ok(Size {
            width: known.width.unwrap_or(natural.min(limit)),
            height: known.height.unwrap_or(lines * 20.),
        })
    }
}
#[test]
fn text_wrapped_by_an_ancestor_max_width_keeps_every_line() {
    for width_only in [false, true] {
        for scroll in [false, true] {
            for main_alignment in [0u8, 2] {
                let mut e = Engine::new(Box::new(WrappingMeasure { width_only }));
                let mut b = BatchBuilder::default();
                // root > (scroll) > column > row > bubble (max width) > text
                b.viewport(400., 300.)
                    .create(1, 1)
                    .create(2, if scroll { 4 } else { 1 })
                    .create(3, 1)
                    .create(4, 1)
                    .create(5, 1)
                    .create(6, 2)
                    .text(6, "0123456789012345678901234567890123456789")
                    .children(1, &[2])
                    .children(2, &[3])
                    .children(3, &[4])
                    .children(4, &[5])
                    .children(5, &[6])
                    .root(1);
                let mut row = layout_payload(4, -1., -1., 1);
                row[21] = main_alignment;
                b.op(8, &row);
                b.op(
                    16,
                    &extended_layout_payload(
                        5,
                        [0.; 4],
                        [-1., -1., 230., -1., -1.],
                        0,
                        0,
                        [15., 10., 15., 10.],
                    ),
                );
                e.flush(&b.finish()).unwrap();
                let case = format!("width_only {width_only} scroll {scroll} main {main_alignment}");
                assert_eq!(e.frame(5).unwrap().width, 230., "{case}");
                assert_eq!(e.frame(6).unwrap().width, 200., "{case}");
                assert_eq!(e.frame(6).unwrap().height, 40., "{case}");
                assert_eq!(e.frame(5).unwrap().height, 60., "{case}");
                assert_eq!(e.frame(4).unwrap().height, 60., "{case}");
            }
        }
    }
}

/// root > row > bubble (max width, 15 padding) > column > text.
fn bubble(e: &mut Engine, text: &str, max_width: f32) -> [f32; 4] {
    let mut b = BatchBuilder::default();
    if e.node(1).is_none() {
        b.viewport(400., 300.)
            .create(1, 1)
            .create(2, 1)
            .create(3, 1)
            .create(4, 1)
            .create(5, 2)
            .children(1, &[2])
            .children(2, &[3])
            .children(3, &[4])
            .children(4, &[5])
            .root(1)
            .op(8, &layout_payload(2, -1., -1., 1));
    }
    b.text(5, text).op(
        16,
        &extended_layout_payload(
            3,
            [0.; 4],
            [-1., -1., max_width, -1., -1.],
            0,
            0,
            [15., 10., 15., 10.],
        ),
    );
    e.flush(&b.finish()).unwrap();
    let (bubble, text) = (e.frame(3).unwrap(), e.frame(5).unwrap());
    [bubble.width, bubble.height, text.width, text.height]
}
#[test]
fn text_wrapped_by_an_ancestor_max_width_follows_content_and_limit_changes() {
    let mut e = Engine::new(Box::new(WrappingMeasure { width_only: true }));
    let long = "0123456789012345678901234567890123456789";
    assert_eq!(bubble(&mut e, long, 230.), [230., 60., 200., 40.]);
    // A short text still hugs its content instead of filling the limit.
    assert_eq!(bubble(&mut e, "short", 230.), [80., 40., 50., 20.]);
    assert_eq!(bubble(&mut e, long, 230.), [230., 60., 200., 40.]);
    assert_eq!(bubble(&mut e, long, 130.), [130., 100., 100., 80.]);
    assert_eq!(bubble(&mut e, long, -1.), [430., 40., 400., 20.]);
}
#[test]
fn nested_columns_are_measured_a_bounded_number_of_times() {
    struct Counting(std::rc::Rc<std::cell::Cell<usize>>);
    impl Measure for Counting {
        fn measure(
            &mut self,
            node: &Node,
            known: Size<Option<f32>>,
            available: Size<AvailableSpace>,
        ) -> Result<Size<f32>> {
            self.0.set(self.0.get() + 1);
            WrappingMeasure { width_only: false }.measure(node, known, available)
        }
    }
    let calls = std::rc::Rc::new(std::cell::Cell::new(0));
    let mut e = Engine::new(Box::new(Counting(calls.clone())));
    let mut b = BatchBuilder::default();
    b.viewport(400., 300.).create(1, 1).root(1);
    for id in 2..=40u32 {
        // Text fields bypass the content cache, so every question is counted.
        b.create(id, if id == 40 { 5 } else { 1 })
            .children(id - 1, &[id]);
    }
    e.flush(&b.finish()).unwrap();
    assert!(calls.get() < 40, "{} measurements", calls.get());
}

/// UILabel and NSTextField treat a zero width as unlimited, so a min-content question returns one line.
struct UikitMeasure(std::rc::Rc<std::cell::Cell<usize>>);
impl Measure for UikitMeasure {
    fn measure(
        &mut self,
        node: &Node,
        known: Size<Option<f32>>,
        available: Size<AvailableSpace>,
    ) -> Result<Size<f32>> {
        self.0.set(self.0.get() + 1);
        let width = match available.width {
            AvailableSpace::MinContent => AvailableSpace::MaxContent,
            other => other,
        };
        let available = Size {
            width,
            height: available.height,
        };
        WrappingMeasure { width_only: false }.measure(node, known, available)
    }
}
#[test]
fn text_wrapped_by_an_ancestor_max_width_keeps_every_line_with_uikit_min_content() {
    let mut e = Engine::new(Box::new(UikitMeasure(Default::default())));
    let long = "0123456789012345678901234567890123456789";
    assert_eq!(bubble(&mut e, long, 230.), [230., 60., 200., 40.]);
    assert_eq!(bubble(&mut e, "short", 230.), [80., 40., 50., 20.]);
    assert_eq!(bubble(&mut e, long, 130.), [130., 100., 100., 80.]);
}
/// Every level clamps to the same width, the worst case for reusing sizes between min-content and known widths.
#[test]
fn nested_max_width_columns_are_measured_a_bounded_number_of_times() {
    for row in [false, true] {
        let calls = std::rc::Rc::new(std::cell::Cell::new(0));
        let mut e = Engine::new(Box::new(UikitMeasure(calls.clone())));
        let mut b = BatchBuilder::default();
        b.viewport(400., 300.).create(1, 1).root(1);
        for id in 2..=40u32 {
            b.create(id, if id == 40 { 5 } else { 1 })
                .children(id - 1, &[id]);
            if id == 40 {
                b.text(id, "0123456789012345678901234567890123456789");
            } else if row && id % 2 == 0 {
                b.op(8, &layout_payload(id, -1., -1., 1));
            } else {
                b.op(
                    16,
                    &extended_layout_payload(
                        id,
                        [0.; 4],
                        [-1., -1., 230., -1., -1.],
                        0,
                        0,
                        [0.; 4],
                    ),
                );
            }
        }
        e.flush(&b.finish()).unwrap();
        assert!(calls.get() < 200, "row {row}: {} measurements", calls.get());
    }
}

/// Words of 40 with gaps of 10. `uikit` answers a min-content question with one unwrapped line, as UILabel does.
struct Words {
    uikit: bool,
}
impl Words {
    fn size(text: &str, limit: f32) -> (f32, f32) {
        let words = text.len() as f32;
        let per_line = ((limit + 10.) / 50.).floor().clamp(1., words);
        (per_line * 50. - 10., (words / per_line).ceil() * 20.)
    }
}
impl Measure for Words {
    fn measure(
        &mut self,
        node: &Node,
        known: Size<Option<f32>>,
        available: Size<AvailableSpace>,
    ) -> Result<Size<f32>> {
        let limit = known.width.unwrap_or(match available.width {
            AvailableSpace::Definite(width) => width,
            AvailableSpace::MinContent if self.uikit => f32::INFINITY,
            AvailableSpace::MinContent => 0.,
            AvailableSpace::MaxContent => f32::INFINITY,
        });
        let (width, height) = Self::size(&node.text, limit);
        Ok(Size {
            width: known.width.unwrap_or(width),
            height: known.height.unwrap_or(height),
        })
    }
}
/// Containers without a height always fit every line of the text below them.
#[test]
fn random_max_width_trees_never_clip_wrapped_text() {
    let mut failures = vec![];
    for seed in 0..6000u64 {
        let mut state = seed.wrapping_mul(0x9e37_79b9_7f4a_7c15) | 1;
        let mut random = |n: u64| {
            state ^= state << 13;
            state ^= state >> 7;
            state ^= state << 17;
            state % n
        };
        let mut e = Engine::new(Box::new(Words {
            uikit: seed % 2 == 0,
        }));
        let mut b = BatchBuilder::default();
        b.viewport(400., 100_000.).create(1, 1).root(1);
        let mut parents = vec![(1u32, 0u32, String::from("root"))];
        let mut texts = vec![];
        let mut next = 2;
        while let Some((parent, depth, path)) = parents.pop() {
            let mut children = vec![];
            for _ in 0..1 + random(2) * u64::from(depth < 2) {
                let id = next;
                next += 1;
                children.push(id);
                if depth > 0 && (depth > 5 || random(4) == 0) {
                    let words = 1 + random(14) as usize;
                    b.create(id, 2).text(id, &"w".repeat(words));
                    texts.push((id, format!("{path} > text({words})")));
                    continue;
                }
                let (max, pad) = (
                    if random(2) == 0 {
                        -1.
                    } else {
                        60. + random(300) as f32
                    },
                    if random(2) == 0 {
                        0.
                    } else {
                        random(20) as f32
                    },
                );
                let row = random(3) == 0;
                b.create(id, 1);
                if row {
                    b.op(8, &layout_payload(id, -1., -1., 1));
                }
                b.op(
                    16,
                    &extended_layout_payload(
                        id,
                        [0.; 4],
                        [-1., -1., max, -1., -1.],
                        0,
                        0,
                        [pad; 4],
                    ),
                );
                let kind = if row { "row" } else { "col" };
                parents.push((
                    id,
                    depth + 1,
                    format!("{path} > {kind}(max {max} pad {pad})"),
                ));
            }
            b.children(parent, &children);
        }
        e.flush(&b.finish()).unwrap();
        for (id, path) in texts {
            let frame = e.frame(id).unwrap();
            let need = Words::size(&e.node(id).unwrap().text, frame.width + 0.6).1;
            if frame.height + 0.6 < need {
                failures.push(format!("seed {seed} {path}: {frame:?} needs {need}"));
            }
            let mut child = id;
            while let Some(parent) = e.parent(child) {
                let (inner, outer) = (e.frame(child).unwrap(), e.frame(parent).unwrap());
                if outer.height + 0.6 < inner.height {
                    failures.push(format!(
                        "seed {seed} {path}: {parent} {outer:?} is lower than {inner:?}"
                    ));
                    break;
                }
                child = parent;
            }
        }
    }
    failures.sort_by_key(String::len);
    assert!(
        failures.is_empty(),
        "{} failures\n{}",
        failures.len(),
        failures[..failures.len().min(12)].join("\n")
    );
}
