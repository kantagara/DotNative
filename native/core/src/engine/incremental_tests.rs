//! Incremental flushes must produce exactly what a from-scratch build produces.
// Test code: unwrap on known-good fixtures and small literal casts.
#![allow(
    clippy::cast_possible_truncation,
    clippy::cast_possible_wrap,
    clippy::cast_sign_loss,
    clippy::unwrap_used
)]
use super::test_tree::{fixture, CountingMeasure};
use super::*;
use crate::testing::BatchBuilder;
use std::{cell::Cell, collections::BTreeMap, rc::Rc};

fn engine() -> Engine {
    Engine::new(Box::new(CountingMeasure(Rc::new(Cell::new(0)))))
}

/// Mirror of the committed tree used to rebuild it in a single batch.
#[derive(Clone, Default)]
struct Mirror {
    children: BTreeMap<u32, Vec<u32>>,
    text: BTreeMap<u32, String>,
    z: BTreeMap<u32, i32>,
}
impl Mirror {
    fn rebuild(&self) -> Engine {
        let mut leaves: Vec<_> = self.text.keys().copied().collect();
        leaves.sort();
        // IDs must increase: create containers and leaves in global ID order.
        let mut all: Vec<(u32, bool)> = self
            .children
            .keys()
            .map(|id| (*id, true))
            .chain(leaves.iter().map(|id| (*id, false)))
            .collect();
        all.sort();
        let mut b = BatchBuilder::default();
        b.viewport(300., 2000.);
        for (id, container) in &all {
            b.create(*id, if *container { 1 } else { 2 });
            if let Some(text) = self.text.get(id) {
                b.text(*id, text);
            }
            if let Some(z) = self.z.get(id) {
                b.z_index(*id, *z);
            }
        }
        for (id, children) in &self.children {
            b.children(*id, children);
        }
        b.root(1);
        uncached_oracle(
            Box::new(CountingMeasure(Rc::new(Cell::new(0)))),
            &b.finish(),
        )
    }
}

/// An engine that asks the platform every question (no shared sizes), fed the
/// current tree in one batch: the oracle for incremental, cached layout.
fn uncached_oracle(measure: Box<dyn Measure>, bytes: &[u8]) -> Engine {
    let mut e = Engine::new(measure);
    e.measured.bypass();
    e.flush(bytes).unwrap();
    e
}

/// Everything a presenter could observe, captured to diff against a later state.
struct Snapshot {
    nodes: imbl::HashMap<u32, Arc<Node>>,
    frames: std::collections::HashMap<u32, Frame>,
    debug: std::collections::HashMap<u32, String>,
}
impl Snapshot {
    fn of(e: &Engine) -> Self {
        Self {
            nodes: e.presentation_nodes(),
            frames: e
                .nodes()
                .map(|(id, _)| (id, e.frame(id).unwrap()))
                .collect(),
            debug: e.nodes().map(|(id, n)| (id, format!("{n:?}"))).collect(),
        }
    }
}

/// Compares a non-full delta with a full diff of two snapshots.
fn verify_delta(before: &Snapshot, after: &Snapshot, delta: &PresentDelta) {
    use std::collections::HashSet;
    assert!(!delta.full);
    let ids = |f: &dyn Fn(u32) -> bool, from: &imbl::HashMap<u32, Arc<Node>>| -> HashSet<u32> {
        from.keys().copied().filter(|id| f(*id)).collect()
    };
    let created = ids(&|id| !before.nodes.contains_key(&id), &after.nodes);
    let removed = ids(&|id| !after.nodes.contains_key(&id), &before.nodes);
    let changed = ids(
        &|id| {
            before
                .nodes
                .get(&id)
                .is_some_and(|old| !Arc::ptr_eq(old, &after.nodes[&id]))
        },
        &after.nodes,
    );
    let moved = ids(
        &|id| {
            before
                .frames
                .get(&id)
                .is_some_and(|old| *old != after.frames[&id])
        },
        &after.nodes,
    );
    assert_eq!(delta.created, created, "created");
    assert_eq!(delta.removed, removed, "removed");
    assert_eq!(delta.changed, changed, "changed");
    assert_eq!(delta.moved, moved, "moved");
    for (id, text) in &after.debug {
        if before.debug.get(id).is_some_and(|old| old != text) {
            assert!(
                delta.changed.contains(id),
                "{id} differs but is not changed"
            );
        }
    }
    assert!(delta.created.is_disjoint(&delta.moved));
}

/// Flushes, takes the delta and validates it against a full diff. The first
/// delta of an engine is full; a second take is empty.
fn checked(e: &mut Engine, bytes: &[u8]) -> PresentDelta {
    let first = e.node_count() == 0;
    let before = Snapshot::of(e);
    e.flush(bytes).unwrap();
    let delta = e.take_present_delta();
    if first {
        assert!(delta.full);
        assert!(delta.created.is_empty() && delta.moved.is_empty());
    } else if !delta.full {
        verify_delta(&before, &Snapshot::of(e), &delta);
    }
    let again = e.take_present_delta();
    assert!(!again.full && again.is_empty());
    delta
}

/// Like `engine`, but text "tall" measures 40 high so content can resize siblings.
struct TallMeasure;
impl Measure for TallMeasure {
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

/// Root 1 with `count` text rows 10.. in a column.
fn list(count: u32) -> (Engine, Vec<u32>) {
    let mut e = Engine::new(Box::new(TallMeasure));
    let rows: Vec<u32> = (10..10 + count).collect();
    let mut b = BatchBuilder::default();
    b.viewport(300., 2000.).create(1, 1);
    for id in &rows {
        b.create(*id, 2).text(*id, "row");
    }
    b.children(1, &rows).root(1);
    assert!(checked(&mut e, &b.finish()).full);
    (e, rows)
}

fn assert_same(actual: &Engine, expected: &Engine) {
    assert_eq!(actual.node_count(), expected.node_count());
    for (id, node) in expected.nodes() {
        let other = actual.node(id).unwrap_or_else(|| panic!("missing {id}"));
        assert_eq!(other.children, node.children, "children of {id}");
        assert_eq!(other.paint_children, node.paint_children, "paint of {id}");
        assert_eq!(other.resolved_flow, node.resolved_flow, "flow of {id}");
        assert_eq!(
            actual.frame(id).unwrap(),
            expected.frame(id).unwrap(),
            "{id}"
        );
        assert_eq!(actual.parent(id), expected.parent(id), "parent of {id}");
    }
}

#[test]
fn incremental_mutations_match_a_from_scratch_build() {
    let mut e = engine();
    let mut m = Mirror::default();
    let mut b = BatchBuilder::default();
    b.viewport(300., 2000.)
        .create(1, 1)
        .create(2, 1)
        .create(3, 1);
    m.children.insert(1, vec![2, 3]);
    m.children.insert(2, vec![]);
    m.children.insert(3, vec![]);
    let mut next = 10;
    for parent in [2, 3] {
        let mut rows = vec![];
        for _ in 0..5 {
            b.create(next, 2).text(next, "row");
            m.text.insert(next, "row".into());
            rows.push(next);
            next += 1;
        }
        b.children(parent, &rows);
        m.children.insert(parent, rows);
    }
    b.children(1, &[2, 3]).root(1);
    assert!(checked(&mut e, &b.finish()).full);
    assert_same(&e, &m.rebuild());

    // Deterministic pseudo-random edits across many generations so both
    // alternating layout trees and presentation-only commits are exercised.
    let mut seed = 0x2545_f491_u32;
    let mut random = |n: u32| {
        seed ^= seed << 13;
        seed ^= seed >> 17;
        seed ^= seed << 5;
        seed % n
    };
    let mut fulls = 0;
    for step in 0..300 {
        let mut b = BatchBuilder::default();
        let containers = [2u32, 3];
        let from = containers[random(2) as usize];
        let to = containers[random(2) as usize];
        match random(6) {
            0 => {
                // Append a new row.
                b.create(next, 2).text(next, "new");
                m.text.insert(next, "new".into());
                let list = m.children.get_mut(&to).unwrap();
                list.insert(random(list.len() as u32 + 1) as usize, next);
                b.children(to, list);
                next += 1;
            }
            1 if !m.children[&from].is_empty() => {
                // Detach then delete a row.
                let list = m.children.get_mut(&from).unwrap();
                let id = list.remove(random(list.len() as u32) as usize);
                b.children(from, list).delete(id);
                m.text.remove(&id);
                m.z.remove(&id);
            }
            2 if !m.children[&from].is_empty() && from != to => {
                // Move a row; random(2) decides whether the new parent lists it
                // first (transiently two parents) or the old parent drops it first.
                let index = random(m.children[&from].len() as u32) as usize;
                let id = m.children.get_mut(&from).unwrap().remove(index);
                m.children.get_mut(&to).unwrap().push(id);
                if random(2) == 0 {
                    b.children(from, &m.children[&from])
                        .children(to, &m.children[&to]);
                } else {
                    b.children(to, &m.children[&to])
                        .children(from, &m.children[&from]);
                }
            }
            3 if !m.children[&from].is_empty() => {
                let list = &m.children[&from];
                let id = list[random(list.len() as u32) as usize];
                let z = random(3) as i32 - 1;
                b.z_index(id, z);
                m.z.insert(id, z);
            }
            4 if !m.children[&from].is_empty() => {
                let list = &m.children[&from];
                let id = list[random(list.len() as u32) as usize];
                let text = "x".repeat(random(40) as usize);
                b.text(id, &text);
                m.text.insert(id, text);
            }
            _ => {
                let list = m.children.get_mut(&from).unwrap();
                list.reverse();
                b.children(from, list);
            }
        }
        if checked(&mut e, &b.finish()).full {
            fulls += 1;
        }
        if step % 10 == 0 {
            assert_same(&e, &m.rebuild());
        }
    }
    assert_same(&e, &m.rebuild());
    // Moving a row between parents is full; most steps are incremental.
    assert!(fulls < 150, "{fulls} full deltas");
}

#[test]
fn structural_errors_are_detected_incrementally_and_roll_back() {
    let mut e = engine();
    e.flush(
        &BatchBuilder::default()
            .viewport(100., 100.)
            .create(1, 1)
            .create(2, 1)
            .create(3, 1)
            .create(4, 2)
            .children(3, &[4])
            .children(2, &[3])
            .children(1, &[2])
            .root(1)
            .finish(),
    )
    .unwrap();
    // Cycle through a moved subtree.
    assert!(e
        .flush(&BatchBuilder::default().children(3, &[4, 2]).finish())
        .is_err());
    // Detached node left behind.
    assert!(e
        .flush(&BatchBuilder::default().children(3, &[]).finish())
        .is_err());
    // Created but never attached.
    assert!(e
        .flush(&BatchBuilder::default().create(5, 2).finish())
        .is_err());
    // Same child listed twice by one parent.
    assert!(e
        .flush(
            &BatchBuilder::default()
                .create(6, 2)
                .children(3, &[4, 6, 6])
                .finish()
        )
        .is_err());
    // Deleting an attached leaf.
    assert!(e
        .flush(&BatchBuilder::default().delete(4).finish())
        .is_err());
    assert_eq!(e.parent(4), Some(3));
    assert_eq!(e.node(3).unwrap().children, [4]);
    // Valid transient double-parenting: list first, unlist second.
    e.flush(
        &BatchBuilder::default()
            .children(2, &[3, 4])
            .children(3, &[])
            .finish(),
    )
    .unwrap();
    assert_eq!(e.parent(4), Some(2));
    // Depth limit applies to subtrees moved below a deep chain.
    let mut b = BatchBuilder::default();
    let mut chain = vec![];
    for id in 100..100 + MAX_DEPTH as u32 {
        b.create(id, 1);
        chain.push(id);
    }
    for pair in chain.windows(2) {
        b.children(pair[0], &[pair[1]]);
    }
    b.children(1, &[2, 100]);
    e.flush(&b.finish()).unwrap();
    let deepest = *chain.last().unwrap();
    assert!(e
        .flush(
            &BatchBuilder::default()
                .children(2, &[4])
                .children(deepest, &[3])
                .finish()
        )
        .is_err());
    assert_eq!(e.parent(3), Some(2));
}

#[test]
fn errors_carry_command_and_node_context() {
    let mut e = engine();
    e.flush(
        &BatchBuilder::default()
            .viewport(100., 100.)
            .create(1, 1)
            .root(1)
            .finish(),
    )
    .unwrap();
    assert!(e
        .flush(&BatchBuilder::default().create(2, 2).text(77, "x").finish())
        .is_err());
    let context = crate::diagnostics::context();
    assert_eq!(context.command_index, Some(1));
    assert_eq!(context.node, Some(77));
    assert!(context.command.as_deref().unwrap().starts_with("Text(77"));
    assert!(context.to_string().contains("command #1 Text(77"));
    // Validation after the command loop names the node but no command.
    assert!(e
        .flush(&BatchBuilder::default().create(3, 2).finish())
        .is_err());
    let context = crate::diagnostics::context();
    assert_eq!(context.command_index, None);
    assert_eq!(context.node, Some(3));
}

#[test]
fn panic_hook_is_idempotent_and_records_location() {
    crate::diagnostics::install_panic_hook();
    crate::diagnostics::install_panic_hook();
    crate::diagnostics::node(42);
    let result = std::panic::catch_unwind(|| panic!("diagnostic probe"));
    assert!(result.is_err());
    let line = crate::diagnostics::take_panic().unwrap();
    assert!(line.contains("diagnostic probe"), "{line}");
    assert!(line.contains("incremental_tests.rs"), "{line}");
    assert!(line.contains("node 42"), "{line}");
}

#[test]
fn both_layout_generations_share_native_text_sizes() {
    let calls = Rc::new(Cell::new(0));
    let mut e = Engine::new(Box::new(CountingMeasure(calls.clone())));
    let mut b = BatchBuilder::default();
    b.viewport(300., 2000.)
        .create(1, 1)
        .create(2, 2)
        .text(2, "first")
        .children(1, &[2])
        .root(1);
    e.flush(&b.finish()).unwrap();
    let per_text = calls.get();
    assert!(per_text > 0);
    // Each flush lays out the other generation, which has not seen the
    // previous flush's node either; only the new node reaches the platform.
    for (id, children) in [(3, vec![2, 3]), (4, vec![2, 3, 4]), (5, vec![2, 3, 4, 5])] {
        let before = calls.get();
        let mut b = BatchBuilder::default();
        b.create(id, 2)
            .text(id, &format!("added {id}"))
            .children(1, &children);
        e.flush(&b.finish()).unwrap();
        assert_eq!(calls.get() - before, per_text, "node {id}");
    }
    // A node repeating a content measured before never reaches it.
    let before = calls.get();
    let mut b = BatchBuilder::default();
    b.create(6, 2)
        .text(6, "added 4")
        .children(1, &[2, 3, 4, 5, 6]);
    e.flush(&b.finish()).unwrap();
    assert_eq!(calls.get(), before);
    assert_eq!(e.frame(6).unwrap().width, e.frame(4).unwrap().width);
    // Changed text is a new node state: measured again, once for both generations.
    let before = calls.get();
    e.flush(&BatchBuilder::default().text(3, "longer text").finish())
        .unwrap();
    assert_eq!(calls.get() - before, per_text);
    assert_eq!(e.frame(3).unwrap().height, 20.);
    let before = calls.get();
    e.flush(&BatchBuilder::default().text(4, "x").finish())
        .unwrap();
    assert_eq!(calls.get() - before, per_text);
    // Deleted nodes release their entries.
    let mut b = BatchBuilder::default();
    b.children(1, &[2]).delete(3).delete(4).delete(5).delete(6);
    e.flush(&b.finish()).unwrap();
    assert_eq!(e.measured.node_count(), 1);
}

fn observe_layout(b: &mut BatchBuilder, id: u32, revision: u32) {
    let mut p = id.to_le_bytes().to_vec();
    p.extend(revision.to_le_bytes());
    b.op(36, &p);
}

/// `special` and `observers` are persistent sets that are copied with every
/// candidate model. They must track a plain `BTreeSet` oracle through many
/// inserts and removals, and a model copied earlier must not see later mutation.
#[test]
fn special_and_observer_sets_match_an_oracle_and_copies_are_isolated() {
    use std::collections::BTreeSet;
    const PAGES: u32 = 2000;
    const OBSERVED: u32 = 2000;
    const BATCHES: u32 = 4;
    // Node 1 is the navigation root, node 2 the first page; it hosts the
    // observed text nodes and is never deleted.
    let mut e = engine();
    let mut next = 3;
    let mut pages: Vec<u32> = vec![2];
    let mut texts: Vec<u32> = vec![];
    let mut special: BTreeSet<u32> = BTreeSet::from([1, 2]);
    let mut observers: BTreeSet<u32> = BTreeSet::new();
    let mut snapshot = None;
    for batch in 0..BATCHES {
        let mut b = BatchBuilder::default();
        if batch == 0 {
            b.viewport(300., 600.).create(1, 10).create(2, 11);
        }
        for _ in 0..PAGES / BATCHES {
            b.create(next, 11);
            special.insert(next);
            pages.push(next);
            next += 1;
        }
        for _ in 0..OBSERVED / BATCHES {
            b.create(next, 2).text(next, "row");
            observe_layout(&mut b, next, 1);
            observers.insert(next);
            texts.push(next);
            next += 1;
        }
        b.children(2, &texts).children(1, &pages);
        if batch == 0 {
            b.navigation(1, 1).root(1);
        }
        e.flush(&b.finish()).unwrap();
        assert_eq!(set_of(&e.model.special), special);
        assert_eq!(set_of(&e.model.observers), observers);
        if batch == BATCHES - 1 {
            snapshot = Some((e.model.clone(), special.clone(), observers.clone()));
        }
    }
    assert_eq!(e.node_count(), 1 + pages.len() + texts.len());

    // Delete every other page (keeping the first) and every other observed
    // text, and clear the observer on every other survivor.
    let mut b = BatchBuilder::default();
    let doomed_pages: Vec<u32> = pages.iter().copied().skip(1).step_by(2).collect();
    let doomed_texts: Vec<u32> = texts.iter().copied().step_by(2).collect();
    pages.retain(|id| !doomed_pages.contains(id));
    texts.retain(|id| !doomed_texts.contains(id));
    b.children(2, &texts).children(1, &pages);
    for id in &doomed_pages {
        b.delete(*id);
        special.remove(id);
    }
    for id in &doomed_texts {
        b.delete(*id);
        observers.remove(id);
    }
    for id in texts.iter().copied().step_by(2) {
        observe_layout(&mut b, id, 0);
        observers.remove(&id);
    }
    e.flush(&b.finish()).unwrap();
    assert_eq!(set_of(&e.model.special), special);
    assert_eq!(set_of(&e.model.observers), observers);
    assert_eq!(e.node_count(), 1 + pages.len() + texts.len());
    // The engine still validates and lays out the surviving tree.
    for id in pages.iter().chain(texts.iter()) {
        assert!(e.frame(*id).is_ok(), "frame of {id}");
    }
    assert!(e.frame(doomed_pages[0]).is_err());

    // The model copied mid-way is unaffected by everything that happened after.
    let (copy, copy_special, copy_observers) = snapshot.unwrap();
    assert_eq!(set_of(&copy.special), copy_special);
    assert_eq!(set_of(&copy.observers), copy_observers);
    assert!(copy.special.len() > e.model.special.len());
}

fn set_of(set: &imbl::OrdSet<u32>) -> std::collections::BTreeSet<u32> {
    set.iter().copied().collect()
}

/// `flush` is exactly `parse` followed by `commit_parsed`.
#[test]
fn flush_and_parse_then_commit_parsed_give_identical_state() {
    for navigation in [false, true] {
        let bytes = fixture(navigation);
        let mut whole = engine();
        whole.flush(&bytes).unwrap();
        let mut halves = engine();
        let commands = Engine::parse(&bytes).unwrap();
        halves.commit_parsed(&commands).unwrap();
        assert_same_state(&whole, &halves);

        // A later incremental batch takes the same path in both engines.
        let follow_up = BatchBuilder::default()
            .text(1_000 + 4_321, "changed")
            .finish();
        whole.flush(&follow_up).unwrap();
        let commands = Engine::parse(&follow_up).unwrap();
        halves.commit_parsed(&commands).unwrap();
        assert_same_state(&whole, &halves);
    }
}

fn assert_same_state(a: &Engine, b: &Engine) {
    assert_eq!(a.node_count(), b.node_count());
    assert_eq!(a.root(), b.root());
    for (id, node) in a.nodes() {
        let other = b.node(id).expect("node present in both");
        assert_eq!(node.revision, other.revision, "revision of {id}");
        assert_eq!(a.frame(id).unwrap(), b.frame(id).unwrap(), "frame of {id}");
    }
}

fn set(ids: &[u32]) -> std::collections::HashSet<u32> {
    ids.iter().copied().collect()
}

#[test]
fn delta_text_change_that_resizes_siblings_moves_the_followers() {
    let (mut e, rows) = list(6);
    let delta = checked(&mut e, &BatchBuilder::default().text(12, "tall").finish());
    assert_eq!(delta.changed, set(&[12]));
    assert!(delta.created.is_empty() && delta.removed.is_empty());
    // The resized row itself and everything after it; earlier rows stay.
    assert_eq!(delta.moved, set(&rows[2..]));
}

#[test]
fn delta_child_reorder_reports_the_parent_and_swapped_rows() {
    let (mut e, _) = list(4);
    let mut b = BatchBuilder::default();
    b.text(10, "tall");
    checked(&mut e, &b.finish());
    let delta = checked(
        &mut e,
        &BatchBuilder::default()
            .children(1, &[13, 12, 11, 10])
            .finish(),
    );
    assert!(delta.changed.contains(&1));
    // Row 11 keeps its offset (40) under the reversed order.
    assert_eq!(delta.moved, set(&[10, 12, 13]));
    assert!(delta.created.is_empty() && delta.removed.is_empty());
}

#[test]
fn delta_insert_and_remove_in_a_long_list_move_only_followers() {
    let (mut e, mut rows) = list(40);
    rows.insert(20, 100);
    let mut b = BatchBuilder::default();
    b.create(100, 2).text(100, "row").children(1, &rows);
    let delta = checked(&mut e, &b.finish());
    assert_eq!(delta.created, set(&[100]));
    assert_eq!(delta.changed, set(&[1]));
    assert_eq!(delta.moved, set(&rows[21..]));
    rows.remove(5);
    let mut b = BatchBuilder::default();
    b.children(1, &rows).delete(15);
    let delta = checked(&mut e, &b.finish());
    assert_eq!(delta.removed, set(&[15]));
    assert_eq!(delta.moved.len(), rows.len() - 5);
    assert!(!delta.moved.contains(&10) && delta.moved.contains(&rows[5]));
}

#[test]
fn delta_deleting_a_subtree_removes_every_descendant() {
    let mut e = engine();
    let mut b = BatchBuilder::default();
    b.viewport(300., 2000.)
        .create(1, 1)
        .create(2, 1)
        .create(3, 1)
        .create(4, 2)
        .create(5, 2)
        .create(6, 2)
        .children(3, &[4, 5])
        .children(2, &[3])
        .children(1, &[2, 6])
        .root(1);
    checked(&mut e, &b.finish());
    let mut b = BatchBuilder::default();
    b.children(1, &[6]).delete(4).delete(5).delete(3).delete(2);
    let delta = checked(&mut e, &b.finish());
    assert_eq!(delta.removed, set(&[2, 3, 4, 5]));
    assert!(delta.created.is_empty());
    assert!(delta.changed.contains(&1));
}

#[test]
fn delta_presentation_only_commit_reports_changed_without_layout() {
    let (mut e, _) = list(5);
    let passes = e.layout_passes;
    let delta = checked(&mut e, &BatchBuilder::default().z_index(12, 3).finish());
    assert_eq!(e.layout_passes, passes);
    // The parent's paint order changed with the z-index.
    assert_eq!(delta.changed, set(&[1, 12]));
    assert!(delta.moved.is_empty() && delta.created.is_empty() && delta.removed.is_empty());
}

#[test]
fn delta_accumulates_across_commits_until_taken() {
    let (mut e, rows) = list(4);
    // Create then delete before a take: neither created nor removed.
    e.flush(
        &BatchBuilder::default()
            .create(50, 2)
            .children(1, &[10, 11, 12, 13, 50])
            .finish(),
    )
    .unwrap();
    e.flush(
        &BatchBuilder::default()
            .children(1, &rows)
            .delete(50)
            .finish(),
    )
    .unwrap();
    let delta = e.take_present_delta();
    assert!(!delta.full);
    assert!(delta.created.is_empty() && delta.removed.is_empty());
    assert_eq!(delta.changed, set(&[1]));
    assert!(delta.moved.is_empty());
    // A resize and a move back between takes is not reported as moved; a
    // text change plus a presentation commit is one changed node.
    e.flush(&BatchBuilder::default().text(10, "tall").finish())
        .unwrap();
    e.flush(&BatchBuilder::default().text(10, "row").finish())
        .unwrap();
    e.flush(&BatchBuilder::default().z_index(11, 1).finish())
        .unwrap();
    let delta = e.take_present_delta();
    assert_eq!(delta.changed, set(&[1, 10, 11]));
    assert!(delta.moved.is_empty());
    // Two layout commits accumulate their moves.
    e.flush(&BatchBuilder::default().text(10, "tall").finish())
        .unwrap();
    e.flush(&BatchBuilder::default().text(12, "tall").finish())
        .unwrap();
    let delta = e.take_present_delta();
    assert_eq!(delta.moved, set(&[10, 11, 12, 13]));
    assert_eq!(delta.changed, set(&[10, 12]));
}

#[test]
fn delta_is_full_for_viewport_and_root_changes_and_invalidation() {
    let (mut e, _) = list(3);
    assert!(
        checked(
            &mut e,
            &BatchBuilder::default().viewport(320., 2000.).finish()
        )
        .full
    );
    let delta = checked(&mut e, &BatchBuilder::default().text(10, "x").finish());
    assert!(!delta.full);
    let mut b = BatchBuilder::default();
    b.create(90, 1).children(90, &[1]).root(90);
    assert!(checked(&mut e, &b.finish()).full);
    assert!(!checked(&mut e, &BatchBuilder::default().text(10, "y").finish()).full);
    e.invalidate_presentation();
    let delta = e.take_present_delta();
    assert!(delta.full && delta.created.is_empty() && delta.changed.is_empty());
    assert!(e.take_present_delta().is_empty());
}

#[test]
fn delta_survives_a_failed_commit() {
    let (mut e, _) = list(3);
    e.flush(&BatchBuilder::default().text(11, "tall").finish())
        .unwrap();
    // Created but never attached: rejected before any state changes.
    assert!(e
        .flush(&BatchBuilder::default().create(60, 2).finish())
        .is_err());
    assert!(e
        .flush(&BatchBuilder::default().text(99, "x").finish())
        .is_err());
    let delta = e.take_present_delta();
    assert!(!delta.full);
    assert_eq!(delta.changed, set(&[11]));
    assert_eq!(delta.moved, set(&[11, 12]));
    assert!(delta.created.is_empty());
}

#[test]
fn delta_pending_sets_stay_bounded_without_presents() {
    let (mut e, _) = list(2);
    for i in 0..3000u32 {
        let text = "x".repeat((i % 7) as usize);
        e.flush(&BatchBuilder::default().text(10 + i % 2, &text).finish())
            .unwrap();
    }
    assert!(e.present.pending_len() <= 2 * e.node_count() + 1024);
}

/// Text measurer with wrapping: 8 wide per character, 20 per line, lines broken
/// at the constraint width (never narrower than the longest word). Every native
/// call is logged with the node's text.
struct WrapMeasure(Rc<std::cell::RefCell<Vec<String>>>);
impl Measure for WrapMeasure {
    fn measure(
        &mut self,
        node: &Node,
        known: Size<Option<f32>>,
        available: Size<AvailableSpace>,
    ) -> Result<Size<f32>> {
        self.0.borrow_mut().push(node.text.to_string());
        let scale = node.style.font_size / 17.;
        let natural = 8. * scale * node.text.len() as f32;
        let word = 8. * scale * node.text.split(' ').map(str::len).max().unwrap_or_default() as f32;
        let limit = known.width.unwrap_or(match available.width {
            AvailableSpace::Definite(width) => width,
            AvailableSpace::MinContent => 0.,
            AvailableSpace::MaxContent => f32::MAX,
        });
        let width = natural.min(limit.max(word));
        let lines = if width > 0. {
            (natural / width).ceil().max(1.)
        } else {
            1.
        };
        Ok(Size {
            width: known.width.unwrap_or(width),
            height: known.height.unwrap_or(20. * scale * lines),
        })
    }
}

/// A virtual list as `ListView` emits it: scroll 1 -> document 2 ->
/// [spacer 3, realized rows..., spacer 4]. Row `item` is a container with a
/// unique title, a label shared by every third row, a description that wraps
/// to the row width (one of four) and a horizontal line of a shared text and
/// a shared button. Odd rows stretch their children, even rows start-align
/// them, so texts are asked both known-width and available-width questions.
/// Rows entering the window always get fresh IDs.
struct WindowList {
    /// Realized rows: (item index, first node ID of the row).
    rows: Vec<(u32, u32)>,
    next_id: u32,
}
impl WindowList {
    const ITEMS: u32 = 200;
    const ESTIMATE: f32 = 96.;
    /// Nodes per row: container, title, label, description, line, shared text, button.
    const ROW_NODES: u32 = 7;

    /// Opcode 8: automatic width, optional height, gap 4, direction (1 is
    /// horizontal) and cross alignment (0 stretches, 1 aligns to the start).
    fn layout(b: &mut BatchBuilder, id: u32, height: Option<f32>, direction: u8, cross: u8) {
        let mut p = id.to_le_bytes().to_vec();
        for value in [-1., height.unwrap_or(-1.), 4., 0.] {
            p.extend(f32::to_le_bytes(value));
        }
        p.extend([direction, 0, cross, 0]);
        b.op(8, &p);
    }
    fn font_size(b: &mut BatchBuilder, id: u32, size: f32) {
        let mut p = id.to_le_bytes().to_vec();
        p.extend(0f32.to_le_bytes());
        p.extend([0; 4]);
        p.extend(0f32.to_le_bytes());
        p.extend([0, 0, 0, 255]);
        p.extend(size.to_le_bytes());
        b.op(3, &p);
    }
    fn texts(item: u32) -> [String; 5] {
        [
            format!("Game number {item}"),
            ["Football", "Basketball", "Tennis"][item as usize % 3].into(),
            // Wraps to a different number of lines for different items.
            "players wanted for a friendly evening match ".repeat(1 + item as usize % 4),
            "Open".into(),
            "Join".into(),
        ]
    }
    /// Creates the nodes of one row starting at `id`.
    fn create_row(b: &mut BatchBuilder, item: u32, id: u32) {
        let [title, label, description, open, join] = Self::texts(item);
        b.create(id, 1);
        Self::layout(b, id, None, 0, (item % 2 == 0) as u8);
        b.create(id + 1, 2).text(id + 1, &title);
        Self::font_size(b, id + 1, 20.);
        b.create(id + 2, 2).text(id + 2, &label);
        b.create(id + 3, 2).text(id + 3, &description);
        b.create(id + 4, 1);
        Self::layout(b, id + 4, None, 1, 0);
        b.create(id + 5, 2).text(id + 5, &open);
        b.create(id + 6, 3).text(id + 6, &join);
        // Three paddings against four descriptions: the same content is asked
        // about under different available widths.
        b.padding(id, [8., 24., 40.][item as usize % 3]);
        b.children(id + 4, &[id + 5, id + 6]);
        b.children(id, &[id + 1, id + 2, id + 3, id + 4]);
    }
    fn spacers(&self, b: &mut BatchBuilder) {
        let first = self.rows.first().map_or(0, |row| row.0);
        let end = self.rows.last().map_or(0, |row| row.0 + 1);
        Self::layout(b, 3, Some(first as f32 * Self::ESTIMATE), 0, 0);
        Self::layout(
            b,
            4,
            Some((Self::ITEMS - end) as f32 * Self::ESTIMATE),
            0,
            0,
        );
    }
    fn window(&self, b: &mut BatchBuilder) {
        let mut children = vec![3];
        children.extend(self.rows.iter().map(|row| row.1));
        children.push(4);
        b.children(2, &children);
    }
    /// The first batch: the shell and the rows of `items`.
    fn build(items: std::ops::Range<u32>) -> (Self, Vec<u8>) {
        let mut list = Self {
            rows: vec![],
            next_id: 10,
        };
        let mut b = BatchBuilder::default();
        b.viewport(390., 844.)
            .create(1, 4)
            .create(2, 1)
            .create(3, 1)
            .create(4, 1);
        for item in items {
            Self::create_row(&mut b, item, list.next_id);
            list.rows.push((item, list.next_id));
            list.next_id += Self::ROW_NODES;
        }
        list.spacers(&mut b);
        list.window(&mut b);
        b.children(1, &[2]).root(1);
        (list, b.finish())
    }
    /// The batch that moves the window to `items`: departed rows are detached
    /// and deleted, entering rows are created under fresh IDs.
    fn shift(&mut self, items: std::ops::Range<u32>) -> Vec<u8> {
        let mut b = BatchBuilder::default();
        let (kept, departed): (Vec<_>, Vec<_>) = std::mem::take(&mut self.rows)
            .into_iter()
            .partition(|row| items.contains(&row.0));
        for item in items {
            let id = match kept.iter().find(|row| row.0 == item) {
                Some(row) => row.1,
                None => {
                    let id = self.next_id;
                    self.next_id += Self::ROW_NODES;
                    Self::create_row(&mut b, item, id);
                    id
                }
            };
            self.rows.push((item, id));
        }
        self.spacers(&mut b);
        self.window(&mut b);
        for (_, id) in departed {
            b.children(id + 4, &[]).children(id, &[]);
            for node in id..id + Self::ROW_NODES {
                b.delete(node);
            }
        }
        b.finish()
    }
    /// The current tree in one batch, for an engine that has seen nothing else.
    fn whole_tree(&self) -> Vec<u8> {
        let mut b = BatchBuilder::default();
        b.viewport(390., 844.)
            .create(1, 4)
            .create(2, 1)
            .create(3, 1)
            .create(4, 1);
        // IDs must increase: rows in the order their IDs were handed out.
        let mut rows = self.rows.clone();
        rows.sort_by_key(|row| row.1);
        for (item, id) in rows {
            Self::create_row(&mut b, item, id);
        }
        self.spacers(&mut b);
        self.window(&mut b);
        b.children(1, &[2]).root(1);
        b.finish()
    }
}

#[test]
fn virtual_list_window_shifts_match_a_from_scratch_layout() {
    let log = Rc::new(std::cell::RefCell::new(Vec::new()));
    let mut e = Engine::new(Box::new(WrapMeasure(log.clone())));
    let (mut list, bytes) = WindowList::build(0..8);
    assert!(checked(&mut e, &bytes).full);
    let oracle = |list: &WindowList| {
        uncached_oracle(Box::new(WrapMeasure(Rc::default())), &list.whole_tree())
    };
    assert_same(&e, &oracle(&list));
    // One row at a time down, a jump, back up over rows seen before, a jump
    // past everything realized, and one row at a time up again.
    let mut windows: Vec<std::ops::Range<u32>> = (1..=12).map(|first| first..first + 8).collect();
    windows.push(30..38);
    windows.extend((4..=12).rev().map(|first| first..first + 8));
    windows.push(120..128);
    windows.extend((112..120).rev().map(|first| first..first + 8));
    let mut seen: std::collections::HashSet<u32> = (0..8).collect();
    for window in windows {
        log.borrow_mut().clear();
        let entering: Vec<u32> = window.clone().filter(|item| !seen.contains(item)).collect();
        let revived = window
            .clone()
            .any(|item| seen.contains(&item) && !list.rows.iter().any(|row| row.0 == item));
        let delta = checked(&mut e, &list.shift(window.clone()));
        assert!(!delta.full, "{window:?}");
        assert_same(&e, &oracle(&list));
        // Only content never measured before reaches the platform: the title
        // of a row seen for the first time, nothing for a row scrolled back in.
        // (Descriptions repeat every four items, labels every three.)
        let natives = log.borrow();
        for text in natives.iter() {
            assert!(
                entering
                    .iter()
                    .any(|item| WindowList::texts(*item).contains(text)),
                "{window:?}: measured {text:?} again"
            );
        }
        if entering.is_empty() {
            assert!(revived);
            assert!(natives.is_empty(), "{window:?}: {natives:?}");
        }
        for item in &entering {
            let title = &WindowList::texts(*item)[0];
            assert!(natives.contains(title), "{window:?}: {title} not measured");
        }
        if window.start > 40 {
            // Every label, description and button content is known by now.
            assert!(natives.iter().all(|text| text.starts_with("Game number")));
        }
        seen.extend(window);
    }
}

#[test]
fn a_content_token_names_one_measured_content() {
    /// Records what each token was used for and fails on a second meaning.
    struct Tokens(Rc<std::cell::RefCell<std::collections::HashMap<u64, String>>>);
    impl Measure for Tokens {
        fn measure(
            &mut self,
            node: &Node,
            _: Size<Option<f32>>,
            _: Size<AvailableSpace>,
        ) -> Result<Size<f32>> {
            panic!("{:?} measured without a content token", node.kind);
        }
        fn measure_content(
            &mut self,
            node: &Node,
            content: u64,
            known: Size<Option<f32>>,
            _: Size<AvailableSpace>,
        ) -> Result<Size<f32>> {
            assert_ne!(content, 0);
            let meaning = format!(
                "{:?} {:?} {} {}",
                node.kind,
                node.text,
                node.style.font_size,
                node.padding()[0]
            );
            let mut tokens = self.0.borrow_mut();
            let known_meaning = tokens.entry(content).or_insert_with(|| meaning.clone());
            assert_eq!(*known_meaning, meaning, "token {content} reused");
            Ok(Size {
                width: known.width.unwrap_or(8. * node.text.len() as f32),
                height: known.height.unwrap_or(node.style.font_size),
            })
        }
    }
    let tokens = Rc::new(std::cell::RefCell::new(std::collections::HashMap::new()));
    let mut e = Engine::new(Box::new(Tokens(tokens.clone())));
    let mut b = BatchBuilder::default();
    b.viewport(300., 2000.).create(1, 1);
    // Same text as a label, a larger label, a padded label and a button, twice.
    let mut children = vec![];
    for id in (10..50).step_by(10) {
        b.create(id, 2).text(id, "same");
        b.create(id + 1, 2).text(id + 1, "same");
        WindowList::font_size(&mut b, id + 1, 24.);
        b.create(id + 2, 2).text(id + 2, "same").padding(id + 2, 6.);
        b.create(id + 3, 3).text(id + 3, "same");
        children.extend([id, id + 1, id + 2, id + 3]);
    }
    b.children(1, &children).root(1);
    e.flush(&b.finish()).unwrap();
    let distinct = tokens.borrow().len();
    assert_eq!(distinct, 4, "{:?}", tokens.borrow());
    // A text change gives the node the token of its new content, old or new.
    e.flush(&BatchBuilder::default().text(10, "other").finish())
        .unwrap();
    assert_eq!(tokens.borrow().len(), 5);
    e.flush(&BatchBuilder::default().text(10, "same").finish())
        .unwrap();
    assert_eq!(tokens.borrow().len(), 5);
    assert_eq!(e.frame(10).unwrap().width, e.frame(20).unwrap().width);
}

fn f(v: f32) -> [u8; 4] {
    v.to_le_bytes()
}
/// Layout record (opcode 8): fixed height, optional gap, column.
fn column(b: &mut BatchBuilder, id: u32, height: f32, gap: f32) {
    let mut p = id.to_le_bytes().to_vec();
    for v in [-1., height, gap, 0.] {
        p.extend(f(v));
    }
    p.extend([0, 0, 0, 0]);
    b.op(8, &p);
}
/// Extended layout (opcode 16): bottom margin and optional vertical padding.
fn extended(b: &mut BatchBuilder, id: u32, margin_bottom: f32, padding_y: Option<f32>) {
    let mut p = id.to_le_bytes().to_vec();
    for v in [0., 0., 0., margin_bottom] {
        p.extend(f(v));
    }
    for _ in 0..5 {
        p.extend(f(-1.));
    }
    p.extend([0, 0]);
    let pad = padding_y.unwrap_or(-1.);
    for v in [
        if padding_y.is_some() { 0. } else { -1. },
        pad,
        if padding_y.is_some() { 0. } else { -1. },
        pad,
    ] {
        p.extend(f(v));
    }
    b.op(16, &p);
}
/// Behavior (opcode 19): absolute with left/right 0 and the given top.
fn absolute(b: &mut BatchBuilder, id: u32, top: f32) {
    let mut p = id.to_le_bytes().to_vec();
    for v in [-1., -1., -1.] {
        p.extend(f(v));
    }
    p.extend([1, 0, 0b0111, 0]);
    for v in [0., top, 0., 0.] {
        p.extend(f(v));
    }
    b.op(19, &p);
}

/// The form of a game editor: a scroll view holding padded, gapped fields, the first of which
/// is a dropdown. Open, the dropdown grows, pulls the next field back with a negative bottom
/// margin and holds absolutely positioned children.
fn dropdown_form(open: bool) -> Vec<u8> {
    let mut b = BatchBuilder::default();
    b.viewport(896., 2000.);
    b.create(1, 1)
        .create(2, 4)
        .create(3, 1)
        .create(4, 1)
        .create(5, 1);
    let rest: Vec<u32> = (6..12).collect();
    for id in &rest {
        b.create(*id, 1);
        column(&mut b, *id, 161., 0.);
    }
    column(&mut b, 2, 1528., 0.);
    column(&mut b, 3, -1., 95.);
    extended(&mut b, 3, 0., Some(69.));
    column(&mut b, 5, 161., 0.);
    let mut kids = vec![4];
    kids.extend(&rest);
    if open {
        b.create(12, 1).create(13, 4);
        column(&mut b, 4, 327., 0.);
        extended(&mut b, 4, -166., None);
        column(&mut b, 12, 161., 0.);
        absolute(&mut b, 12, 0.);
        column(&mut b, 13, 138., 0.);
        absolute(&mut b, 13, 189.);
        b.z_index(4, 30).children(4, &[5, 12, 13]);
    } else {
        column(&mut b, 4, 161., 0.);
        b.children(4, &[5]);
    }
    b.children(1, &[2])
        .children(2, &[3])
        .children(3, &kids)
        .root(1);
    b.finish()
}

fn fields_height(e: &Engine) -> f32 {
    e.frame(3).unwrap().height
}

#[test]
fn an_open_dropdown_keeps_the_height_of_its_fields() {
    let mut fresh = engine();
    checked(&mut fresh, &dropdown_form(true));
    assert!(
        fields_height(&fresh) > 1800.,
        "fresh {}",
        fields_height(&fresh)
    );
}

/// Opening the dropdown of a laid-out form must size the content as a from-scratch build does.
#[test]
fn opening_a_dropdown_incrementally_keeps_the_height_of_its_fields() {
    let mut e = engine();
    checked(&mut e, &dropdown_form(false));
    let closed = fields_height(&e);
    assert!(closed > 1800., "closed {closed}");
    let mut b = BatchBuilder::default();
    b.create(12, 1).create(13, 4);
    column(&mut b, 4, 327., 0.);
    extended(&mut b, 4, -166., None);
    column(&mut b, 12, 161., 0.);
    absolute(&mut b, 12, 0.);
    column(&mut b, 13, 138., 0.);
    absolute(&mut b, 13, 189.);
    b.z_index(4, 30).children(4, &[5, 12, 13]);
    checked(&mut e, &b.finish());
    assert!(
        fields_height(&e) > 1800.,
        "open {} (closed {closed})",
        fields_height(&e)
    );
}

fn check_negative_margin_shrink(row: bool, shrink: f32, minimum: f32, expected: f32) {
    let mut b = BatchBuilder::default();
    b.viewport(150., 150.)
        .create(1, 1)
        .create(2, 1)
        .create(3, 1);
    let mut root = 1u32.to_le_bytes().to_vec();
    for v in [-1., -1., 0., 0.] {
        root.extend(f(v));
    }
    root.extend([u8::from(row), 0, 0, 0]);
    b.op(8, &root);
    for (id, factor) in [(2u32, shrink), (3, 1.)] {
        let mut layout = id.to_le_bytes().to_vec();
        for v in [100., 100., 0., 0.] {
            layout.extend(f(v));
        }
        layout.extend([0; 4]);
        b.op(8, &layout);
        let mut flex = id.to_le_bytes().to_vec();
        flex.extend(f(factor));
        b.op(14, &flex);
    }
    let mut ext = 2u32.to_le_bytes().to_vec();
    let (left, top, min_width, min_height) = if row {
        (0., -1., minimum, -1.)
    } else {
        (-1., 0., -1., minimum)
    };
    for v in [left, top, 0., 0., min_width, min_height, -1., -1., -1.] {
        ext.extend(f(v));
    }
    ext.extend([0; 2]);
    for _ in 0..4 {
        ext.extend(f(-1.));
    }
    b.op(16, &ext).children(1, &[2, 3]).root(1);
    let mut e = engine();
    checked(&mut e, &b.finish());
    for (id, want) in [(2, expected), (3, 150. - expected)] {
        let frame = e.frame(id).unwrap();
        let actual = if row { frame.width } else { frame.height };
        assert!(
            (actual - want).abs() < 0.01,
            "row={row} child {id}: {actual} vs {want}"
        );
    }
}

#[test]
fn negative_margin_preserves_fractional_shrink() {
    for row in [false, true] {
        check_negative_margin_shrink(row, 0.5, -1., 100. - 50. / 3.);
    }
}

#[test]
fn negative_margin_preserves_zero_shrink_with_explicit_minimum() {
    for row in [false, true] {
        check_negative_margin_shrink(row, 0., 20., 100.);
    }
}

#[test]
fn negative_margin_stops_affecting_shrink_when_parent_gets_a_fixed_height() {
    let mut b = BatchBuilder::default();
    b.viewport(150., 300.)
        .create(1, 1)
        .create(2, 1)
        .create(3, 1)
        .create(4, 1);
    column(&mut b, 2, -1., 0.);
    column(&mut b, 3, 100., 0.);
    column(&mut b, 4, 100., 0.);
    extended(&mut b, 3, -1., None);
    for (id, factor) in [(3u32, 0.5), (4, 1.)] {
        let mut flex = id.to_le_bytes().to_vec();
        flex.extend(f(factor));
        b.op(14, &flex);
    }
    b.children(1, &[2]).children(2, &[3, 4]).root(1);
    let mut e = engine();
    checked(&mut e, &b.finish());
    // Populate both layout generations before changing just the parent.
    let mut gap = BatchBuilder::default();
    column(&mut gap, 2, -1., 1.);
    checked(&mut e, &gap.finish());
    let mut resize = BatchBuilder::default();
    column(&mut resize, 2, 150., 0.);
    checked(&mut e, &resize.finish());
    let height = e.frame(3).unwrap().height;
    assert!((height - (100. - 49. / 3.)).abs() < 0.01, "{height}");
}
