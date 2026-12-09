//! Release-mode timing harness for incremental flushes. Run with
//! `cargo test --release --lib engine::perf -- --ignored --nocapture`.
use super::*;
use std::time::{Duration, Instant};

#[derive(Default)]
pub(crate) struct Batch {
    payload: Vec<u8>,
    count: u32,
}
impl Batch {
    pub(crate) fn op(&mut self, op: u8, p: &[u8]) -> &mut Self {
        self.payload.push(op);
        self.payload.extend((p.len() as u32).to_le_bytes());
        self.payload.extend(p);
        self.count += 1;
        self
    }
    pub(crate) fn create(&mut self, id: u32, kind: u8) -> &mut Self {
        let mut p = id.to_le_bytes().to_vec();
        p.push(kind);
        self.op(1, &p)
    }
    pub(crate) fn text(&mut self, id: u32, text: &str) -> &mut Self {
        let mut p = id.to_le_bytes().to_vec();
        p.extend((text.len() as u32).to_le_bytes());
        p.extend(text.as_bytes());
        self.op(2, &p)
    }
    pub(crate) fn children(&mut self, id: u32, children: &[u32]) -> &mut Self {
        let mut p = id.to_le_bytes().to_vec();
        p.extend((children.len() as u32).to_le_bytes());
        for child in children {
            p.extend(child.to_le_bytes());
        }
        self.op(4, &p)
    }
    pub(crate) fn root(&mut self, id: u32) -> &mut Self {
        self.op(5, &id.to_le_bytes())
    }
    pub(crate) fn delete(&mut self, id: u32) -> &mut Self {
        self.op(6, &id.to_le_bytes())
    }
    pub(crate) fn viewport(&mut self, w: f32, h: f32) -> &mut Self {
        let mut p = w.to_le_bytes().to_vec();
        p.extend(h.to_le_bytes());
        self.op(7, &p)
    }
    pub(crate) fn z_index(&mut self, id: u32, z: i32) -> &mut Self {
        let mut p = id.to_le_bytes().to_vec();
        p.extend(z.to_le_bytes());
        self.op(22, &p)
    }
    pub(crate) fn navigation(&mut self, id: u32, pages: u32) -> &mut Self {
        let mut control = id.to_le_bytes().to_vec();
        for value in [pages as f32, 0., pages as f32] {
            control.extend(value.to_le_bytes());
        }
        control.extend([0u8; 12]);
        self.op(9, &control)
    }
    pub(crate) fn register_font(&mut self, key: u32, family: &str, data: &[u8]) -> &mut Self {
        let mut asset = key.to_le_bytes().to_vec();
        asset.extend((family.len() as u32).to_le_bytes());
        asset.extend(family.as_bytes());
        asset.extend((data.len() as u32).to_le_bytes());
        asset.extend(data);
        self.op(39, &asset)
    }
    pub(crate) fn bytes(&self) -> Vec<u8> {
        let mut b = b"DNTV\x01\x00\x10\x00".to_vec();
        b.extend(((16 + self.payload.len()) as u32).to_le_bytes());
        b.extend(self.count.to_le_bytes());
        b.extend(&self.payload);
        b
    }
}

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
    let mut b = Batch::default();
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
    e.flush(&b.bytes()).unwrap();
    (e, calls)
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
            e.flush(&Batch::default().text(FIRST_ROW + 4_321, &text).bytes())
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
                    &Batch::default()
                        .z_index(FIRST_ROW + 77, (i % 2) as i32)
                        .bytes(),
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
                    &Batch::default()
                        .create(next, 2)
                        .text(next, "appended")
                        .children(section, &rows)
                        .bytes(),
                )
                .unwrap();
                rows.pop();
                e.flush(
                    &Batch::default()
                        .children(section, &rows)
                        .delete(next)
                        .bytes(),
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
                &Batch::default()
                    .register_font(key, "DotNativeTest", data)
                    .bytes(),
            )
            .unwrap();
        });
        println!(
            "[{tag}]   measure calls per font registration: {:.1}",
            (calls.get() - before) as f64 / 23.
        );
    }
}
