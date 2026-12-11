//! Release-mode timing harness for incremental flushes. Run with
//! `cargo test --release --lib engine::perf -- --ignored --nocapture`.
// Test-only timing harness: fixture literals and counters.
#![allow(
    clippy::cast_possible_truncation,
    clippy::cast_possible_wrap,
    clippy::cast_sign_loss,
    clippy::unwrap_used
)]
use super::*;
use crate::testing::BatchBuilder;
use std::time::{Duration, Instant};

pub(crate) struct CountingMeasure(pub std::rc::Rc<std::cell::Cell<usize>>);
impl Measure for CountingMeasure {
    fn navigation_bar_height(&mut self, _: f32) -> f32 {
        54.
    }
    fn measure(
        &mut self,
        node: &Node,
        known: Size<Option<f32>>,
        _: Size<AvailableSpace>,
    ) -> Result<Size<f32>> {
        self.0.set(self.0.get() + 1);
        Ok(Size {
            width: known.width.unwrap_or(8. * node.text.len() as f32),
            height: known.height.unwrap_or(20.),
        })
    }
}

const SECTIONS: u32 = 100;
const ROWS: u32 = 100;
const FIRST_ROW: u32 = 1_000;

/// (Navigation -> page ->) scroll -> document -> 100 sections x 100 text rows.
fn build(navigation: bool) -> (Engine, std::rc::Rc<std::cell::Cell<usize>>) {
    let calls = std::rc::Rc::new(std::cell::Cell::new(0));
    let mut e = Engine::new(Box::new(CountingMeasure(calls.clone())));
    e.flush(&fixture(navigation)).unwrap();
    (e, calls)
}

/// The wire bytes of the fixture tree built by `build`.
pub(crate) fn fixture(navigation: bool) -> Vec<u8> {
    let mut b = BatchBuilder::default();
    b.viewport(390., 844.);
    let document = 4;
    if navigation {
        b.create(1, 10)
            .create(2, 11)
            .create(3, 4)
            .create(document, 1);
        b.children(3, &[document])
            .children(2, &[3])
            .children(1, &[2]);
        b.navigation(1, 1);
    } else {
        b.create(3, 4).create(document, 1).children(3, &[document]);
    }
    let sections: Vec<u32> = (0..SECTIONS).map(|s| 100 + s).collect();
    for &section in &sections {
        b.create(section, 1);
    }
    for (s, &section) in sections.iter().enumerate() {
        let s = s as u32;
        let rows: Vec<u32> = (0..ROWS).map(|r| FIRST_ROW + s * ROWS + r).collect();
        for &row in &rows {
            b.create(row, 2).text(row, "row text");
        }
        b.children(section, &rows);
    }
    b.children(document, &sections);
    b.root(if navigation { 1 } else { 3 });
    b.finish()
}

fn time(label: &str, iterations: u32, mut f: impl FnMut(u32)) -> Duration {
    for i in 0..3 {
        f(i);
    }
    let start = Instant::now();
    for i in 0..iterations {
        f(i + 3);
    }
    let per = start.elapsed() / iterations;
    println!("{label:<44} {:>10.1} us/flush", per.as_secs_f64() * 1e6);
    per
}

#[test]
#[ignore = "timing harness; run in release with --ignored --nocapture"]
fn incremental_flush_timings() {
    for navigation in [false, true] {
        let tag = if navigation { "nav" } else { "plain" };
        let start = Instant::now();
        let (mut e, calls) = build(navigation);
        println!(
            "[{tag}] initial flush of {} nodes: {:.2} ms",
            e.node_count(),
            start.elapsed().as_secs_f64() * 1e3
        );
        let before = calls.get();
        time(&format!("[{tag}] text change, one leaf"), 200, |i| {
            // Distinct text every flush: neither layout generation has it cached.
            let text = format!("changed text {}", "x".repeat(i as usize % 50));
            e.flush(
                &BatchBuilder::default()
                    .text(FIRST_ROW + 4_321, &text)
                    .finish(),
            )
            .unwrap();
        });
        println!(
            "[{tag}]   measure calls per text flush: {:.1}",
            (calls.get() - before) as f64 / 203.
        );
        time(
            &format!("[{tag}] z-index change (presentation)"),
            200,
            |i| {
                e.flush(
                    &BatchBuilder::default()
                        .z_index(FIRST_ROW + 77, (i % 2) as i32)
                        .finish(),
                )
                .unwrap();
            },
        );
        let mut next = 2_000_000;
        time(
            &format!("[{tag}] append+delete one row (2 flushes)"),
            200,
            |_| {
                let section = 150;
                let mut rows: Vec<u32> = (0..ROWS).map(|r| FIRST_ROW + 50 * ROWS + r).collect();
                rows.push(next);
                e.flush(
                    &BatchBuilder::default()
                        .create(next, 2)
                        .text(next, "appended")
                        .children(section, &rows)
                        .finish(),
                )
                .unwrap();
                rows.pop();
                e.flush(
                    &BatchBuilder::default()
                        .children(section, &rows)
                        .delete(next)
                        .finish(),
                )
                .unwrap();
                next += 1;
            },
        );
        let data = include_bytes!("../../tests/fixtures/DotNativeTest.ttf");
        let mut key = 0;
        let before = calls.get();
        time(&format!("[{tag}] register font no node uses"), 20, |_| {
            key += 1;
            e.flush(
                &BatchBuilder::default()
                    .register_font(key, "DotNativeTest", data)
                    .finish(),
            )
            .unwrap();
        });
        println!(
            "[{tag}]   measure calls per font registration: {:.1}",
            (calls.get() - before) as f64 / 23.
        );
    }
}

fn layout_op(b: &mut BatchBuilder, id: u32, width: f32, height: f32, direction: u8) {
    let mut p = id.to_le_bytes().to_vec();
    for value in [width, height, 0., 0.] {
        p.extend(value.to_le_bytes());
    }
    p.extend([direction, 0, 0, 0]);
    b.op(8, &p);
}
/// One card: VStack > [HStack > [VStack > [text, text], text], HStack > [text, text, text]].
const ROW_NODES: u32 = 10;
fn card(b: &mut BatchBuilder, base: u32) {
    for (i, kind) in [1u8, 1, 1, 2, 2, 2, 1, 2, 2, 2].iter().enumerate() {
        b.create(base + i as u32, *kind);
        if *kind == 2 {
            b.text(base + i as u32, "some card text");
        }
    }
    layout_op(b, base + 1, -1., -1., 1);
    layout_op(b, base + 6, -1., -1., 1);
    b.children(base + 2, &[base + 3, base + 4])
        .children(base + 1, &[base + 2, base + 5])
        .children(base + 6, &[base + 7, base + 8, base + 9])
        .children(base, &[base + 1, base + 6]);
}
#[test]
#[ignore = "timing harness; run in release with --ignored --nocapture"]
fn virtual_window_shift_timings() {
    const WINDOW: u32 = 40;
    let calls = std::rc::Rc::new(std::cell::Cell::new(0));
    let mut e = Engine::new(Box::new(CountingMeasure(calls.clone())));
    let mut b = BatchBuilder::default();
    b.viewport(390., 844.);
    // root > [header text, scroll > document > [before, rows.., after]]
    b.create(1, 1)
        .create(2, 2)
        .text(2, "header")
        .create(3, 4)
        .create(4, 1);
    b.create(5, 1).create(6, 1);
    layout_op(&mut b, 5, -1., 0., 0);
    layout_op(&mut b, 6, -1., 100_000., 0);
    let id = |row: u32| 1_000 + row * ROW_NODES;
    let mut children = vec![5];
    for row in 0..WINDOW {
        card(&mut b, id(row));
        children.push(id(row));
    }
    children.push(6);
    b.children(4, &children)
        .children(3, &[4])
        .children(1, &[2, 3])
        .root(1);
    b.op(37, &3u32.to_le_bytes());
    e.flush(&b.finish()).unwrap();
    println!(
        "initial measure calls: {} ({} per row)",
        calls.get(),
        calls.get() / WINDOW as usize
    );
    let before = calls.get();
    let mut first = 0;
    time("window shift by one row", 200, |_| {
        let mut b = BatchBuilder::default();
        let entering = first + WINDOW;
        card(&mut b, id(entering));
        layout_op(&mut b, 5, -1., 100. * (first + 1) as f32, 0);
        layout_op(&mut b, 6, -1., 100_000. - 100. * (first + 1) as f32, 0);
        let mut children = vec![5];
        children.extend((first + 1..=entering).map(id));
        children.push(6);
        b.children(4, &children);
        for n in (0..ROW_NODES).rev() {
            b.delete(id(first) + n);
        }
        e.flush(&b.finish()).unwrap();
        first += 1;
    });
    println!(
        "measure calls per shift: {:.1}",
        (calls.get() - before) as f64 / 203.
    );
    let before = calls.get();
    time("spacer heights only", 200, |i| {
        let mut b = BatchBuilder::default();
        layout_op(&mut b, 5, -1., 100. * first as f32 + 1. + (i % 7) as f32, 0);
        e.flush(&b.finish()).unwrap();
    });
    println!(
        "measure calls per spacer change: {:.1}",
        (calls.get() - before) as f64 / 203.
    );
}
