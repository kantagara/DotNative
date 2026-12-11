//! Incremental flushes must produce exactly what a from-scratch build produces.
// Test code: unwrap on known-good fixtures and small literal casts.
#![allow(
    clippy::cast_possible_truncation,
    clippy::cast_possible_wrap,
    clippy::cast_sign_loss,
    clippy::unwrap_used
)]
use super::perf::{fixture, CountingMeasure};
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
        let mut e = engine();
        e.flush(&b.finish()).unwrap();
        e
    }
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
    e.flush(&b.finish()).unwrap();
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
        e.flush(&b.finish()).unwrap();
        if step % 10 == 0 {
            assert_same(&e, &m.rebuild());
        }
    }
    assert_same(&e, &m.rebuild());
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
        b.create(id, 2).text(id, "added").children(1, &children);
        e.flush(&b.finish()).unwrap();
        assert_eq!(calls.get() - before, per_text, "node {id}");
    }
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
    b.children(1, &[2]).delete(3).delete(4).delete(5);
    e.flush(&b.finish()).unwrap();
    assert_eq!(e.text_sizes.len(), 1);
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
