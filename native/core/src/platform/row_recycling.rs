//! Transfer complete compatible row trees between logical items.
//!
//! A row that leaves a virtual list and a row that enters it rarely do so in
//! the same commit (the leading and trailing window edges cross row boundaries
//! at different scroll offsets), so the native views of a departed row are
//! kept ("parked") in a small per-list pool until a later row of the same shape
//! arrives. No parked tree survives its list or a full present, and item data
//! never survives: a revived view is configured from scratch for its new node.
//! Logical IDs are never reused.
mod alignment;

use crate::engine::NodeTree;
use crate::{Kind, Node, PresentDelta};
use std::{
    collections::{HashMap, HashSet},
    sync::Arc,
};

/// Parked row trees kept per virtual list. A steady scroll needs one or two;
/// the rest absorbs direction changes and rows of other shapes.
pub(crate) const MAX_PARKED_ROWS: usize = 8;

/// (kind, child count) of every node of a row tree in preorder.
type Shape = Vec<(u8, usize)>;

/// A row tree that left the document in this commit, or one that entered it.
struct Row {
    shape: Shape,
    /// Preorder, root first.
    ids: Vec<u32>,
}

/// Where the views for an incoming row can come from.
enum Source {
    Departed(usize),
    Parked(usize),
}

struct Tree {
    shape: Shape,
    /// Preorder, root first.
    ids: Vec<u32>,
    /// The node value each id's view last presented.
    nodes: Vec<Arc<Node>>,
}

/// What one commit does with row views. An adapter applies it in this order:
/// move `transfers`, keep the views of the ids the pool now holds
/// ([`RowPool::holds`]) instead of deleting them, and delete `evicted`.
#[derive(Debug, Default)]
pub(crate) struct Recycling {
    /// (old, new): the native view of `old` now presents `new`. `old` was
    /// removed by this commit or parked by an earlier one.
    pub transfers: Vec<(u32, u32)>,
    /// Roots of the row trees this commit parks. Their ids (and those of their
    /// descendants) are in the delta's `removed` set and the pool holds them:
    /// the views stay alive, the root detached from the native hierarchy.
    pub parked_roots: Vec<u32>,
    /// Ids parked by an earlier commit whose views must be destroyed now.
    pub evicted: Vec<u32>,
    /// The last presented node of every `old` in `transfers` that came out of
    /// the pool (those are not in the adapter's applied snapshot any more).
    pub revived: Vec<(u32, Arc<Node>)>,
}

impl Recycling {
    /// AppKit window attachment is expensive even for a passive label. Rebind
    /// complete, shape-compatible subtrees replaced under the same stack in
    /// this commit. Never park these views or change the logical node IDs.
    #[cfg(target_os = "macos")]
    pub(crate) fn reuse_static_children(
        &mut self,
        previous: &crate::ids::SharedIdMap<Arc<Node>>,
        engine: &impl NodeTree,
        delta: &PresentDelta,
    ) {
        if delta.full || delta.created.is_empty() || delta.removed.is_empty() {
            return;
        }
        // Virtual list documents have cell hosts and their own transfer plan.
        // Exclude both documents even if a list switched its document.
        let mut documents = HashSet::new();
        for list in touched_lists(engine, delta) {
            if let Some(old) = previous.get(&list) {
                documents.extend(old.children.first().copied());
            }
            if let Some(new) = engine.node(list) {
                documents.extend(new.children.first().copied());
            }
        }
        for parent in &delta.changed {
            let (Some(old), Some(new)) = (previous.get(parent), engine.node(*parent)) else {
                continue;
            };
            if old.kind != Kind::VStack
                || new.kind != Kind::VStack
                || old.children == new.children
                || documents.contains(parent)
                || engine
                    .parent(*parent)
                    .and_then(|p| engine.node(p))
                    .is_some_and(|n| n.virtual_list)
            {
                continue;
            }

            let mut departed: HashMap<Shape, Vec<Vec<u32>>> = HashMap::new();
            for &id in &old.children {
                if !delta.removed.contains(&id) {
                    continue;
                }
                let (mut ids, mut shape) = (Vec::new(), Vec::new());
                if tree(
                    id,
                    &|i| previous.get(&i).map(AsRef::as_ref).filter(passive),
                    &|i| delta.removed.contains(&i),
                    &mut ids,
                    &mut shape,
                ) {
                    departed.entry(shape).or_default().push(ids);
                }
            }
            if departed.is_empty() {
                continue;
            }
            for &id in &new.children {
                if !delta.created.contains(&id) {
                    continue;
                }
                let (mut ids, mut shape) = (Vec::new(), Vec::new());
                if tree(
                    id,
                    &|i| engine.node(i).filter(passive),
                    &|i| delta.created.contains(&i),
                    &mut ids,
                    &mut shape,
                ) {
                    if let Some(old_ids) = departed.get_mut(&shape).and_then(Vec::pop) {
                        self.transfers.extend(old_ids.into_iter().zip(ids));
                    }
                }
            }
        }
    }

    /// `applied` plus the revived nodes: the snapshot in which every `old` of
    /// `transfers` resolves, for planners that diff a transferred view's old
    /// node against its new one (accessibility).
    pub(crate) fn previous(
        &self,
        applied: &crate::ids::SharedIdMap<Arc<Node>>,
    ) -> crate::ids::SharedIdMap<Arc<Node>> {
        let mut previous = applied.clone();
        for (id, node) in &self.revived {
            previous.insert(*id, node.clone());
        }
        previous
    }
}

/// The parked rows of every virtual list. One per adapter registry.
#[derive(Default)]
pub(crate) struct RowPool {
    /// Parked trees by list, oldest first.
    lists: HashMap<u32, Vec<Tree>>,
    /// Every parked id.
    ids: HashSet<u32>,
    /// Whether a row may take over part of a tree of another shape.
    adapts: bool,
}

impl RowPool {
    /// A pool for hosts that order the children of a recycled view themselves: a row without
    /// a tree of its shape takes the most similar one and only the difference is created.
    #[cfg(any(test, target_os = "android", target_os = "ios"))]
    pub(crate) fn adapting() -> Self {
        Self {
            adapts: true,
            ..Self::default()
        }
    }

    /// Whether the view of `id` is parked. Adapters keep such a view (and its
    /// event bindings) when its node is removed.
    pub(crate) fn holds(&self, id: u32) -> bool {
        self.ids.contains(&id)
    }

    /// Number of parked ids (the adapters' debug consistency checks).
    // Release desktop builds use it in the GTK smoke only.
    #[cfg_attr(not(any(test, debug_assertions)), allow(dead_code))]
    pub(crate) fn len(&self) -> usize {
        self.ids.len()
    }

    /// Plans this commit's row view transfers and updates the pool.
    /// `previous` is the snapshot the adapter applied last. A full present
    /// pairs rows within the commit only and empties the pool.
    pub(crate) fn plan(
        &mut self,
        previous: &crate::ids::SharedIdMap<Arc<Node>>,
        engine: &impl NodeTree,
        delta: &PresentDelta,
    ) -> Recycling {
        let mut out = Recycling::default();
        let dead: Vec<u32> = self
            .lists
            .keys()
            .filter(|id| delta.full || !engine.node(**id).is_some_and(|n| n.virtual_list))
            .copied()
            .collect();
        for list in dead {
            for tree in self.lists.remove(&list).unwrap_or_default() {
                self.evict(tree, &mut out);
            }
        }
        for list_id in touched_lists(engine, delta) {
            self.plan_list(previous, engine, list_id, !delta.full, &mut out);
        }
        out
    }

    fn evict(&mut self, tree: Tree, out: &mut Recycling) {
        for id in &tree.ids {
            self.ids.remove(id);
        }
        out.evicted.extend(tree.ids);
    }

    fn plan_list(
        &mut self,
        previous: &crate::ids::SharedIdMap<Arc<Node>>,
        engine: &impl NodeTree,
        list_id: u32,
        park: bool,
        out: &mut Recycling,
    ) {
        let Some(list) = engine.node(list_id).filter(|n| n.virtual_list) else {
            return;
        };
        let Some(document) = list.children.first().and_then(|id| engine.node(*id)) else {
            return;
        };
        let mut departed = departed_rows(previous, engine, list_id);
        let mut unmatched = incoming_rows(previous, engine, &document.children);
        unmatched.retain(|row| !self.take_equal(list_id, row, &mut departed, out));
        if self.adapts {
            for row in &unmatched {
                self.take_similar(list_id, row, &mut departed, out);
            }
        }
        if park {
            let leftover = departed.into_iter().flatten().collect();
            self.park(list_id, leftover, previous, out);
        }
    }

    /// Hands a complete tree of the same shape to `row`.
    fn take_equal(
        &mut self,
        list_id: u32,
        row: &Row,
        departed: &mut [Option<Row>],
        out: &mut Recycling,
    ) -> bool {
        let equal = |old: &Option<Row>| old.as_ref().is_some_and(|old| old.shape == row.shape);
        // A row leaving in this commit first: its views stay mounted.
        let source = if let Some(index) = departed.iter().rposition(equal) {
            Source::Departed(index)
        } else {
            // The most recently parked tree of this shape.
            let parked = self.lists.get(&list_id).map_or(&[][..], Vec::as_slice);
            match parked.iter().rposition(|tree| tree.shape == row.shape) {
                Some(index) => Source::Parked(index),
                None => return false,
            }
        };
        let all: Vec<_> = (0..row.ids.len()).map(|i| (i, i)).collect();
        self.transfer(list_id, source, &all, row, departed, out);
        true
    }

    /// Hands the tree that shares most views to `row`, if it covers at least half of them.
    fn take_similar(
        &mut self,
        list_id: u32,
        row: &Row,
        departed: &mut [Option<Row>],
        out: &mut Recycling,
    ) {
        let parked = self.lists.get(&list_id).map_or(&[][..], Vec::as_slice);
        let parked = parked
            .iter()
            .enumerate()
            .map(|(index, tree)| (Source::Parked(index), &tree.shape));
        let leaving = departed
            .iter()
            .enumerate()
            .filter_map(|(index, old)| Some((Source::Departed(index), &old.as_ref()?.shape)));
        let best = parked
            .chain(leaving)
            .map(|(source, shape)| (source, alignment::align(shape, &row.shape)))
            .max_by_key(|(_, pairs)| pairs.len());
        if let Some((source, pairs)) = best {
            if pairs.len() * 2 >= row.ids.len() {
                self.transfer(list_id, source, &pairs, row, departed, out);
            }
        }
    }

    /// Moves the views at `pairs` (old, new) from `source` to `row`. The other views of a
    /// departed tree are deleted with their nodes; those of a parked one are evicted.
    fn transfer(
        &mut self,
        list_id: u32,
        source: Source,
        pairs: &[(usize, usize)],
        row: &Row,
        departed: &mut [Option<Row>],
        out: &mut Recycling,
    ) {
        match source {
            Source::Departed(index) => {
                if let Some(old) = departed[index].take() {
                    out.transfers
                        .extend(pairs.iter().map(|&(from, to)| (old.ids[from], row.ids[to])));
                }
            }
            Source::Parked(index) => {
                let Some(trees) = self.lists.get_mut(&list_id) else {
                    return;
                };
                let tree = trees.remove(index);
                for id in &tree.ids {
                    self.ids.remove(id);
                }
                for &(from, to) in pairs {
                    out.revived.push((tree.ids[from], tree.nodes[from].clone()));
                    out.transfers.push((tree.ids[from], row.ids[to]));
                }
                let taken: HashSet<usize> = pairs.iter().map(|&(from, _)| from).collect();
                let rest = tree.ids.iter().enumerate();
                out.evicted
                    .extend(rest.filter(|(i, _)| !taken.contains(i)).map(|(_, id)| *id));
            }
        }
    }

    /// Parks what nobody took; beyond the cap the oldest parked trees go
    /// first, then the earliest rows of this commit are not parked at all.
    fn park(
        &mut self,
        list_id: u32,
        mut leftover: Vec<Row>,
        previous: &crate::ids::SharedIdMap<Arc<Node>>,
        out: &mut Recycling,
    ) {
        if leftover.len() > MAX_PARKED_ROWS {
            leftover.drain(..leftover.len() - MAX_PARKED_ROWS);
        }
        if leftover.is_empty() {
            return;
        }
        let mut parked = self.lists.remove(&list_id).unwrap_or_default();
        let excess = (parked.len() + leftover.len()).saturating_sub(MAX_PARKED_ROWS);
        for tree in parked.drain(..excess) {
            self.evict(tree, out);
        }
        for Row { shape, ids } in leftover {
            let nodes: Vec<Arc<Node>> = ids
                .iter()
                .filter_map(|id| previous.get(id).cloned())
                .collect();
            // `tree` resolved every id in `previous`.
            debug_assert_eq!(nodes.len(), ids.len());
            out.parked_roots.push(ids[0]);
            self.ids.extend(ids.iter().copied());
            parked.push(Tree { shape, ids, nodes });
        }
        self.lists.insert(list_id, parked);
    }
}

/// Complete removed row trees of the list's previous document, in document order.
fn departed_rows(
    previous: &crate::ids::SharedIdMap<Arc<Node>>,
    engine: &impl NodeTree,
    list_id: u32,
) -> Vec<Option<Row>> {
    let document = previous
        .get(&list_id)
        .and_then(|list| list.children.first())
        .and_then(|id| previous.get(id));
    let rows = document.map_or(&[][..], |document| &document.children[..]);
    rows.iter()
        .filter_map(|row| {
            read_row(*row, &|id| previous.get(&id).map(AsRef::as_ref), &|id| {
                engine.node(id).is_none()
            })
        })
        .map(Some)
        .collect()
}

/// Row trees that are new as a whole, in document order.
fn incoming_rows(
    previous: &crate::ids::SharedIdMap<Arc<Node>>,
    engine: &impl NodeTree,
    rows: &[u32],
) -> Vec<Row> {
    rows.iter()
        .filter_map(|row| {
            read_row(*row, &|id| engine.node(id), &|id| {
                !previous.contains_key(&id)
            })
        })
        .collect()
}

fn read_row<'a>(
    root: u32,
    get: &impl Fn(u32) -> Option<&'a Node>,
    absent: &impl Fn(u32) -> bool,
) -> Option<Row> {
    let (mut ids, mut shape) = (Vec::new(), Vec::new());
    tree(root, get, absent, &mut ids, &mut shape).then_some(Row { shape, ids })
}

#[cfg(target_os = "macos")]
fn passive(node: &&Node) -> bool {
    matches!(node.kind, Kind::VStack | Kind::Text)
        && node.gestures.mask == 0
        && node.swipe_actions.is_empty()
        && !node.control.focus_requested
        && node.semantics == Default::default()
        && node.accessibility_actions == Default::default()
}

/// Collects the row tree under `id` and whether all of it can change hands:
/// every node is a plain container, text, button, image or icon that is
/// `absent` from the other snapshot (so no surviving node is stolen) and is
/// not being pressed, hovered or focused.
fn tree<'a>(
    id: u32,
    get: &impl Fn(u32) -> Option<&'a Node>,
    absent: &impl Fn(u32) -> bool,
    ids: &mut Vec<u32>,
    shape: &mut Shape,
) -> bool {
    let Some(node) = get(id) else { return false };
    if ids.len() >= 256
        || !absent(id)
        || !matches!(
            node.kind,
            Kind::VStack | Kind::Text | Kind::Button | Kind::Image | Kind::Icon
        )
        || !node.background_image.is_empty()
        || crate::events::is_interacting(id)
    {
        return false;
    }
    ids.push(id);
    shape.push((node.kind as u8, node.children.len()));
    node.children
        .iter()
        .all(|child| tree(*child, get, absent, ids, shape))
}

/// Virtual lists whose own node or document node was created or changed (all
/// virtual lists on a full present). Rows are children of the document, so a
/// list outside this set neither gained nor lost a row.
pub(crate) fn touched_lists(engine: &impl NodeTree, delta: &PresentDelta) -> Vec<u32> {
    if delta.full {
        return engine
            .nodes()
            .filter(|(_, n)| n.virtual_list)
            .map(|(id, _)| id)
            .collect();
    }
    let mut lists = HashSet::new();
    for id in delta.created.iter().chain(delta.changed.iter()) {
        let Some(node) = engine.node(*id) else {
            continue;
        };
        if node.virtual_list {
            lists.insert(*id);
        } else if let Some(parent) = engine.parent(*id) {
            if engine
                .node(parent)
                .is_some_and(|p| p.virtual_list && p.children.first() == Some(id))
            {
                lists.insert(parent);
            }
        }
    }
    lists.into_iter().collect()
}

/// Same-commit transfers only, over every virtual list.
#[cfg(test)]
pub(crate) fn plan(
    previous: &crate::ids::SharedIdMap<Arc<Node>>,
    engine: &impl NodeTree,
) -> Vec<(u32, u32)> {
    RowPool::default()
        .plan(previous, engine, &PresentDelta::full())
        .transfers
}

#[cfg(test)]
#[allow(clippy::unwrap_used)]
mod tests {
    use super::*;
    use crate::testing::BatchBuilder;
    use crate::Engine;

    /// A virtual list (1) with document 2 and no rows.
    fn list() -> (Engine, crate::ids::SharedIdMap<Arc<Node>>) {
        let mut e = crate::tests::engine();
        e.auto_present = false;
        let mut b = BatchBuilder::default();
        b.create(1, 4)
            .create(2, 1)
            .children(1, &[2])
            .root(1)
            .viewport(400., 400.);
        b.op(37, &1u32.to_le_bytes());
        e.flush(&b.finish()).unwrap();
        assert!(e.take_present_delta().full);
        let applied = e.presentation_nodes();
        (e, applied)
    }

    /// Replaces the rows of the document. A row `r` is a container with a text
    /// (`r + 1`) and an image (`r + 2`); `plain` rows have the text only.
    fn rows(
        e: &mut Engine,
        applied: &mut crate::ids::SharedIdMap<Arc<Node>>,
        pool: &mut RowPool,
        rows: &[u32],
        plain: &[u32],
    ) -> Recycling {
        let previous: Vec<u32> = e.node(2).unwrap().children.clone();
        let mut b = BatchBuilder::default();
        for row in rows.iter().filter(|row| !previous.contains(row)) {
            b.create(*row, 1).create(row + 1, 2);
            if plain.contains(row) {
                b.children(*row, &[row + 1]);
            } else {
                b.create(row + 2, 8).children(*row, &[row + 1, row + 2]);
            }
        }
        b.children(2, rows);
        for row in previous.iter().filter(|row| !rows.contains(row)) {
            let children = e.node(*row).unwrap().children.clone();
            b.children(*row, &[]);
            for child in children {
                b.delete(child);
            }
            b.delete(*row);
        }
        e.flush(&b.finish()).unwrap();
        let delta = e.take_present_delta();
        assert!(!delta.full);
        let plan = pool.plan(applied, e, &delta);
        for root in &plan.parked_roots {
            assert!(delta.removed.contains(root) && pool.holds(*root));
        }
        for (old, new) in &plan.transfers {
            assert!(!pool.holds(*old) && delta.created.contains(new));
            assert!(plan.previous(applied).contains_key(old));
        }
        *applied = e.presentation_nodes();
        plan
    }

    #[test]
    fn a_departed_row_is_revived_by_a_later_row_of_its_shape() {
        let (mut e, mut applied) = list();
        let mut pool = RowPool::default();
        let plan = rows(&mut e, &mut applied, &mut pool, &[10, 20], &[]);
        assert!(plan.transfers.is_empty() && plan.parked_roots.is_empty());
        // Row 10 leaves alone: parked, with its descendants.
        let plan = rows(&mut e, &mut applied, &mut pool, &[20], &[]);
        assert_eq!(plan.parked_roots, [10]);
        assert!(plan.transfers.is_empty() && plan.evicted.is_empty());
        assert!(pool.holds(10) && pool.holds(11) && pool.holds(12) && pool.len() == 3);
        // A row of another shape does not take it.
        let plan = rows(&mut e, &mut applied, &mut pool, &[20, 30], &[30]);
        assert!(plan.transfers.is_empty() && pool.len() == 3);
        // The next row of its shape does, commits later.
        let plan = rows(&mut e, &mut applied, &mut pool, &[20, 30, 40], &[30]);
        assert_eq!(plan.transfers, [(10, 40), (11, 41), (12, 42)]);
        assert_eq!(
            plan.revived.iter().map(|(id, _)| *id).collect::<Vec<_>>(),
            [10, 11, 12]
        );
        assert_eq!(plan.revived[1].1.kind, Kind::Text);
        assert!(pool.len() == 0 && plan.evicted.is_empty());
    }

    #[test]
    fn rows_of_one_commit_pair_before_the_pool_and_the_rest_is_parked() {
        let (mut e, mut applied) = list();
        let mut pool = RowPool::default();
        rows(&mut e, &mut applied, &mut pool, &[10, 20, 30], &[]);
        let plan = rows(&mut e, &mut applied, &mut pool, &[30], &[]);
        assert_eq!(plan.parked_roots, [10, 20]);
        // 30 leaves and 40 enters together: paired directly, the pool is untouched.
        let plan = rows(&mut e, &mut applied, &mut pool, &[40], &[]);
        assert_eq!(plan.transfers, [(30, 40), (31, 41), (32, 42)]);
        assert!(plan.revived.is_empty() && plan.parked_roots.is_empty());
        // Two more rows take the parked trees, newest first.
        let plan = rows(&mut e, &mut applied, &mut pool, &[40, 50, 60], &[]);
        assert_eq!(plan.transfers[0], (20, 50));
        assert_eq!(plan.transfers[3], (10, 60));
        assert_eq!(pool.len(), 0);
    }

    #[test]
    fn the_pool_is_bounded_and_evicts_its_oldest_trees() {
        let (mut e, mut applied) = list();
        let mut pool = RowPool::default();
        let first: Vec<u32> = (1..=10).map(|row| row * 10).collect();
        rows(&mut e, &mut applied, &mut pool, &first, &[]);
        // Ten rows leave at once: only the last MAX_PARKED_ROWS are parked.
        let plan = rows(&mut e, &mut applied, &mut pool, &[500], &[500]);
        assert_eq!(plan.parked_roots.len(), MAX_PARKED_ROWS);
        assert_eq!(plan.parked_roots[0], 30);
        assert!(plan.evicted.is_empty() && !pool.holds(10) && !pool.holds(20));
        assert_eq!(pool.len(), MAX_PARKED_ROWS * 3);
        // One more departure evicts the oldest parked tree.
        rows(&mut e, &mut applied, &mut pool, &[500, 600], &[500, 600]);
        let plan = rows(&mut e, &mut applied, &mut pool, &[500], &[500]);
        assert_eq!(plan.parked_roots, [600]);
        assert_eq!(plan.evicted, [30, 31, 32]);
        assert!(!pool.holds(30) && pool.holds(40) && pool.holds(600));
        assert_eq!(pool.len(), MAX_PARKED_ROWS * 3 - 1);
    }

    #[test]
    fn a_full_present_or_a_removed_list_empties_the_pool() {
        let (mut e, mut applied) = list();
        let mut pool = RowPool::default();
        rows(&mut e, &mut applied, &mut pool, &[10, 20], &[]);
        rows(&mut e, &mut applied, &mut pool, &[20], &[]);
        assert!(pool.holds(10));
        let mut evicted = pool.plan(&applied, &e, &PresentDelta::full()).evicted;
        evicted.sort_unstable();
        assert_eq!(evicted, [10, 11, 12]);
        assert_eq!(pool.len(), 0);
        // A full present parks nothing either.
        rows(&mut e, &mut applied, &mut pool, &[20, 30], &[]);
        let mut b = BatchBuilder::default();
        b.children(2, &[30]).children(20, &[]);
        b.delete(21).delete(22).delete(20);
        e.flush(&b.finish()).unwrap();
        e.take_present_delta();
        let plan = pool.plan(&applied, &e, &PresentDelta::full());
        assert!(plan.parked_roots.is_empty() && pool.len() == 0);
        applied = e.presentation_nodes();
        // The list goes away while a row is parked.
        rows(&mut e, &mut applied, &mut pool, &[], &[]);
        assert!(pool.holds(30));
        let mut b = BatchBuilder::default();
        b.create(900, 1)
            .root(900)
            .children(1, &[])
            .delete(2)
            .delete(1);
        e.flush(&b.finish()).unwrap();
        let delta = e.take_present_delta();
        let mut evicted = pool.plan(&applied, &e, &delta).evicted;
        evicted.sort_unstable();
        assert_eq!(evicted, [30, 31, 32]);
        assert_eq!(pool.len(), 0);
    }

    #[test]
    fn an_adapting_pool_reuses_the_common_part_of_another_shape() {
        let (mut e, mut applied) = list();
        let mut pool = RowPool::adapting();
        rows(&mut e, &mut applied, &mut pool, &[10, 20], &[]);
        rows(&mut e, &mut applied, &mut pool, &[20], &[]);
        // The parked row has an image that the plain one does not need.
        let plan = rows(&mut e, &mut applied, &mut pool, &[20, 30], &[30]);
        assert_eq!(plan.transfers, [(10, 30), (11, 31)]);
        assert_eq!(plan.evicted, [12]);
        assert_eq!(pool.len(), 0);
        // A row that leaves in the same commit gives its views directly. Its image goes with
        // its node, so nothing is evicted or parked.
        let plan = rows(&mut e, &mut applied, &mut pool, &[30, 40], &[40]);
        assert_eq!(plan.transfers, [(20, 40), (21, 41)]);
        assert!(plan.evicted.is_empty() && plan.parked_roots.is_empty());
        // The other way round only the image is created.
        let plan = rows(&mut e, &mut applied, &mut pool, &[40, 50], &[]);
        assert_eq!(plan.transfers, [(30, 50), (31, 51)]);
        assert_eq!(pool.len(), 0);
    }

    #[test]
    fn an_adapting_pool_prefers_an_equal_shape() {
        let (mut e, mut applied) = list();
        let mut pool = RowPool::adapting();
        rows(&mut e, &mut applied, &mut pool, &[10, 20, 30], &[20]);
        rows(&mut e, &mut applied, &mut pool, &[30], &[]);
        let plan = rows(&mut e, &mut applied, &mut pool, &[30, 40, 50], &[40]);
        assert_eq!(
            plan.transfers,
            [(20, 40), (21, 41), (10, 50), (11, 51), (12, 52)]
        );
        assert!(plan.evicted.is_empty() && pool.len() == 0);
    }

    #[test]
    fn an_interacting_row_is_not_parked() {
        let (mut e, mut applied) = list();
        let mut pool = RowPool::default();
        rows(&mut e, &mut applied, &mut pool, &[10, 20], &[]);
        crate::events::emit(11, 7, 1., String::new());
        let plan = rows(&mut e, &mut applied, &mut pool, &[20], &[]);
        assert!(plan.parked_roots.is_empty() && pool.len() == 0);
        crate::events::retain_bindings(|_| false);
        while crate::events::take_for_test().is_some() {}
    }
}
