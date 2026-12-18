use super::*;

// Explicit fixture metrics, only compiled in tests. Production uses OS measurement.
pub(super) struct FixtureMeasure;
impl Measure for FixtureMeasure {
    fn navigation_bar_height(&mut self, _: f32) -> f32 {
        54.
    }
    fn measure(
        &mut self,
        node: &Node,
        known: Size<Option<f32>>,
        _: Size<AvailableSpace>,
    ) -> Result<Size<f32>> {
        Ok(Size {
            width: known.width.unwrap_or(40.),
            height: known.height.unwrap_or(if node.text.as_ref() == "tall" {
                40.
            } else {
                20.
            }),
        })
    }
}
pub(crate) fn engine() -> Engine {
    let mut engine = Engine::new(Box::new(FixtureMeasure));
    // Every commit of every fixture is cross-checked against a full diff.
    engine.auto_present = true;
    engine
}
pub(crate) fn initial() -> Vec<u8> {
    BatchBuilder::default()
        .viewport(200., 300.)
        .create(1, 1)
        .padding(1, 10.)
        .create(2, 2)
        .text(2, "é\0🙂")
        .create(3, 3)
        .text(3, "button")
        .children(1, &[2, 3])
        .root(1)
        .finish()
}
pub(super) fn layout_payload(id: u32, width: f32, height: f32, direction: u8) -> Vec<u8> {
    let mut p = id.to_le_bytes().to_vec();
    for value in [width, height, 0., 0.] {
        p.extend(value.to_le_bytes());
    }
    p.extend([direction, 0, 0, 0]);
    p
}
pub(super) fn typography_payload(id: u32, weight: u16) -> Vec<u8> {
    let mut p = id.to_le_bytes().to_vec();
    p.extend(weight.to_le_bytes());
    p.extend([1, 2]);
    p.extend(2i32.to_le_bytes());
    p.push(5);
    p.extend(1f32.to_le_bytes());
    p.extend(30f32.to_le_bytes());
    p.push(3);
    p.extend(4u32.to_le_bytes());
    p.extend(b"Test");
    p
}
