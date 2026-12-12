use super::*;
use crate::testing::BatchBuilder;

pub(super) fn run() {
    let mut batch = BatchBuilder::default();
    for (id, kind) in [(1u32, 1u8), (2, 12), (3, 12), (4, 12)] {
        batch.create(id, kind);
    }
    batch.children(1, &[2, 3, 4]);
    batch.root(1);
    batch.viewport(640., 480.);
    let bytes = batch.finish();
    let mut engine = Engine::new(Box::new(NativeMeasurer::default()));
    engine.flush(&bytes).unwrap();
    let mut registry = Registry::new(gtk::Fixed::new());
    // The old implementation formed a cycle after its second commit. Two-radio
    // fixtures cannot expose that bug. Activation then never returned.
    for _ in 0..20 {
        registry
            .present_delta(&engine, &crate::PresentDelta::full())
            .unwrap();
        for selected in 2..=4 {
            let button = registry.entries[&selected]
                .control
                .as_ref()
                .unwrap()
                .downcast_ref::<gtk::CheckButton>()
                .unwrap();
            button.set_active(true);
            for id in 2..=4 {
                assert_eq!(
                    registry.entries[&id]
                        .control
                        .as_ref()
                        .unwrap()
                        .downcast_ref::<gtk::CheckButton>()
                        .unwrap()
                        .is_active(),
                    id == selected
                );
            }
        }
    }
    // Moving members between groups must unlink the previous native group.
    let alternate = gtk::CheckButton::new();
    registry
        .entries
        .get_mut(&3)
        .unwrap()
        .set_radio_group(&alternate);
    registry
        .present_delta(&engine, &crate::PresentDelta::full())
        .unwrap();
    registry.entries[&3]
        .control
        .as_ref()
        .unwrap()
        .downcast_ref::<gtk::CheckButton>()
        .unwrap()
        .set_active(true);
    println!("PASS GTK three-radio repeated commits, activation and regrouping");
}
