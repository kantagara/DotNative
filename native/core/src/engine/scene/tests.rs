use super::{NodeTree, Scene, SceneUpdate};
use crate::testing::BatchBuilder;
use crate::tests::support::{engine, initial};
use crate::Engine;

fn flush(engine: &mut Engine, build: impl FnOnce(&mut BatchBuilder)) {
    let mut batch = BatchBuilder::default();
    build(&mut batch);
    engine.flush(&batch.finish()).expect("valid batch");
}

fn take(engine: &mut Engine, previous: &Scene) -> SceneUpdate {
    engine
        .take_scene_update(previous)
        .expect("frames are known")
}

/// The scene holds exactly what the engine holds.
fn assert_same(scene: &Scene, engine: &Engine) {
    assert_eq!(scene.root(), engine.root());
    assert_eq!(scene.node_count(), engine.node_count());
    for (id, node) in engine.nodes() {
        assert!(scene.node(id).is_some_and(|n| std::ptr::eq(n, node)));
        assert_eq!(scene.parent(id), engine.parent(id));
        assert_eq!(
            scene.frame(id).expect("scene frame"),
            engine.frame(id).expect("engine frame")
        );
    }
}

/// An engine that presented two leaves, and the scene of that present.
fn presented() -> (Engine, Scene) {
    let mut engine = engine();
    engine.auto_present = false;
    engine.flush(&initial()).expect("valid batch");
    let update = take(&mut engine, &Scene::default());
    assert!(update.delta.full);
    assert_same(&update.scene, &engine);
    (engine, update.scene)
}

#[test]
fn a_scene_follows_created_moved_and_removed_nodes() {
    let (mut engine, first) = presented();
    flush(&mut engine, |b| {
        b.text(2, "tall")
            .create(4, 2)
            .text(4, "new")
            .children(1, &[2, 4])
            .delete(3);
    });
    let update = take(&mut engine, &first);
    assert!(!update.delta.full);
    assert!(update.delta.created.contains(&4) && update.delta.removed.contains(&3));
    assert_same(&update.scene, &engine);
}

#[test]
fn an_earlier_scene_does_not_change() {
    let (mut engine, first) = presented();
    let text = |scene: &Scene| scene.node(2).expect("node 2").text.to_string();
    let before = text(&first);
    flush(&mut engine, |b| {
        b.text(2, "other");
    });
    let second = take(&mut engine, &first).scene;
    assert_eq!(text(&first), before);
    assert_eq!(text(&second), "other");
}

#[test]
fn merged_updates_equal_one_update_over_both_commits() {
    let (mut engine, first) = presented();
    flush(&mut engine, |b| {
        b.text(2, "tall")
            .create(4, 2)
            .create(5, 2)
            .children(1, &[2, 3, 4, 5]);
    });
    let mut merged = take(&mut engine, &first);
    flush(&mut engine, |b| {
        b.text(4, "later").children(1, &[2, 5]).delete(3).delete(4);
    });
    let second = take(&mut engine, &merged.scene);
    merged.merge(second);
    let ids = |set: &crate::ids::IdSet| {
        let mut ids: Vec<u32> = set.iter().copied().collect();
        ids.sort_unstable();
        ids
    };
    // Node 4 came and went before anything was shown.
    assert_eq!(ids(&merged.delta.created), [5]);
    assert_eq!(ids(&merged.delta.removed), [3]);
    assert!(merged.delta.changed.contains(&2) && merged.delta.changed.contains(&1));
    assert_same(&merged.scene, &engine);
}

#[test]
fn a_full_update_stays_full_when_merged() {
    let (mut engine, first) = presented();
    engine.invalidate_presentation();
    let mut merged = take(&mut engine, &first);
    flush(&mut engine, |b| {
        b.text(2, "tall");
    });
    let later = take(&mut engine, &merged.scene);
    merged.merge(later);
    assert!(merged.delta.full && merged.delta.changed.is_empty());
    assert_same(&merged.scene, &engine);
}
