//! Fixtures shared by the layout and measurement regression tests.
use super::*;
use crate::testing::BatchBuilder;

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

/// Scroll document with 100 sections of 100 rows, optionally in a navigation stack.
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
    for (s, &section) in (0..SECTIONS).zip(&sections) {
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
