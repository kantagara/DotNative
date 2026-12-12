//! What one presentation pass must visit. A full delta walks the whole tree as
//! before; otherwise the ids come from the delta and from small persistent
//! indexes (virtual lists, scroll views, navigations) kept in the `Registry`.
use super::Registry;
use crate::{Engine, Frame, Kind, Node, PresentDelta, Result};
use std::{collections::HashSet, sync::Arc};

type Nodes = imbl::HashMap<u32, Arc<Node>>;

/// The ids every phase of `Registry::sync` iterates.
pub(super) struct Visit {
    /// (id, parent, parent-relative frame), parents before children on a full delta.
    pub(super) ids: Vec<(u32, u32, Frame)>,
    /// Containers whose paint order and radio groups must be restored.
    pub(super) containers: Vec<u32>,
}

impl Registry {
    /// Keeps the virtual-list index equal to the live nodes with `virtual_list`.
    pub(super) fn update_indexes(&mut self, delta: &PresentDelta, nodes: &Nodes) {
        if delta.full {
            self.lists = nodes
                .iter()
                .filter(|(_, n)| n.virtual_list)
                .map(|(id, _)| *id)
                .collect();
            return;
        }
        for id in &delta.removed {
            self.lists.remove(id);
        }
        for id in delta.created.iter().chain(&delta.changed) {
            if nodes.get(id).is_some_and(|n| n.virtual_list) {
                self.lists.insert(*id);
            } else {
                self.lists.remove(id);
            }
        }
    }

    /// Number of live nodes carrying accessibility semantics or actions, after
    /// `delta`; only the accessibility plan's "anything to do" test reads it.
    pub(super) fn semantic_count(&self, engine: &Engine, delta: &PresentDelta) -> usize {
        use crate::accessibility::has_semantics;
        if delta.full {
            return engine.nodes().filter(|(_, n)| has_semantics(n)).count();
        }
        let old = |id: &u32| self.snapshot.get(id).is_some_and(|n| has_semantics(n));
        let new = |id: &u32| engine.node(*id).is_some_and(has_semantics);
        let mut count = self.semantic_nodes as isize;
        count -= delta.removed.iter().filter(|id| old(id)).count() as isize;
        count -= delta.changed.iter().filter(|id| old(id)).count() as isize;
        count += delta.changed.iter().filter(|id| new(id)).count() as isize;
        count += delta.created.iter().filter(|id| new(id)).count() as isize;
        count.max(0) as usize
    }

    /// Ids for the virtual-list recycling plan: every list on a full delta,
    /// otherwise lists whose list or document node was created or replaced
    /// (an unchanged document keeps its rows, so nothing can be recycled).
    pub(super) fn recycling_lists(&self, engine: &Engine, delta: &PresentDelta) -> Vec<u32> {
        let touched = |id: &u32| delta.created.contains(id) || delta.changed.contains(id);
        self.lists
            .iter()
            .filter(|list| {
                delta.full
                    || touched(list)
                    || engine
                        .node(**list)
                        .and_then(|n| n.children.first())
                        .is_some_and(touched)
            })
            .copied()
            .collect()
    }

    /// Chooses what the phases visit.
    ///
    /// Incremental ids are the touched nodes (created, replaced or moved); the
    /// children of every touched node whose child or paint order differs from
    /// what was applied and that are not already applied under it (they may
    /// have been reparented without changing themselves); and scroll views
    /// whose child moved, because their extent derives from the children's frames.
    pub(super) fn visit(
        &self,
        engine: &Engine,
        delta: &PresentDelta,
        nodes: &Nodes,
    ) -> Result<Visit> {
        if delta.full {
            let ids = crate::platform::desktop::hierarchy(engine)?;
            let containers = ids.iter().map(|(id, _, _)| *id).collect();
            return Ok(Visit { ids, containers });
        }
        let mut wanted: HashSet<u32> = delta.touched().collect();
        let mut containers = Vec::new();
        for id in delta.created.iter().chain(&delta.changed) {
            let node = &nodes[id];
            let reordered = self
                .entries
                .get(id)
                .and_then(|e| e.applied.as_ref())
                .is_none_or(|old| {
                    old.children != node.children || old.paint_children != node.paint_children
                });
            if reordered {
                containers.push(*id);
                // A child already under this container needs nothing of its own;
                // the container restores its order below.
                wanted.extend(
                    node.children
                        .iter()
                        .copied()
                        .filter(|child| self.entries.get(child).is_none_or(|e| e.parent != *id)),
                );
            }
        }
        // A navigation re-hides its pages after any commit and may have moved a
        // page to the top mid-transition: keep restoring its paint order.
        containers.extend(self.navigation.keys().copied());
        for id in &delta.moved {
            if let Some(parent) = engine.parent(*id) {
                if self
                    .entries
                    .get(&parent)
                    .is_some_and(|e| e.scroll.is_some())
                {
                    wanted.insert(parent);
                }
            }
        }
        let mut ids = Vec::with_capacity(wanted.len());
        for id in wanted {
            ids.push((id, engine.parent(id).unwrap_or(0), engine.frame(id)?));
        }
        ids.sort_unstable_by_key(|(id, _, _)| *id);
        Ok(Visit { ids, containers })
    }

    /// Debug-only safety net: after any sync the adapter state equals the tree.
    #[cfg(debug_assertions)]
    pub(super) fn assert_consistent(&self, engine: &Engine, nodes: &Nodes) {
        if engine.root() == 0 {
            return;
        }
        assert_eq!(self.entries.len(), nodes.len(), "an entry per live node");
        for (id, node) in nodes {
            let entry = &self.entries[id];
            assert!(
                entry.applied.as_ref().is_some_and(|a| Arc::ptr_eq(a, node)),
                "node {id} was not applied"
            );
            assert_eq!(
                entry.parent,
                engine.parent(*id).unwrap_or(0),
                "parent of {id}"
            );
            assert_eq!(
                entry.scroll_binding.is_some(),
                self.scrolls.contains(id),
                "scroll index for {id}"
            );
            assert_eq!(
                node.kind == Kind::Navigation,
                self.navigation.contains_key(id),
                "navigation index for {id}"
            );
            assert_eq!(
                node.virtual_list,
                self.lists.contains(id),
                "list index {id}"
            );
            if node.virtual_list {
                for row in &nodes[&node.children[0]].children {
                    assert!(self.row_hosts.contains_key(row), "row host for {row}");
                }
            }
        }
        assert!(self.row_hosts.keys().all(|id| nodes.contains_key(id)));
        assert_eq!(
            self.semantic_nodes,
            engine
                .nodes()
                .filter(|(_, n)| crate::accessibility::has_semantics(n))
                .count(),
            "semantic node count"
        );
    }
}

/// Plans the transfer of whole row trees between logical items. A full delta
/// uses the shared `platform::row_recycling::plan`; otherwise only `lists`
/// are examined instead of every node in the engine.
pub(super) fn recycle(
    previous: &Nodes,
    engine: &Engine,
    delta: &PresentDelta,
    lists: Vec<u32>,
) -> Vec<(u32, u32)> {
    if delta.full {
        return crate::platform::row_recycling::plan(previous, engine);
    }
    let result = recycle_lists(previous, engine, lists);
    #[cfg(debug_assertions)]
    {
        let (mut full, mut incremental) = (
            crate::platform::row_recycling::plan(previous, engine),
            result.clone(),
        );
        full.sort_unstable();
        incremental.sort_unstable();
        debug_assert_eq!(full, incremental, "incremental recycling plan differs");
    }
    result
}

fn recycle_lists(
    previous: &Nodes,
    engine: &Engine,
    lists: impl IntoIterator<Item = u32>,
) -> Vec<(u32, u32)> {
    use std::collections::HashMap;
    fn tree<'a>(
        id: u32,
        get: &impl Fn(u32) -> Option<&'a Node>,
        absent: &impl Fn(u32) -> bool,
        ids: &mut Vec<u32>,
        shape: &mut Vec<(u8, usize)>,
    ) -> bool {
        let Some(node) = get(id) else { return false };
        if ids.len() >= 256
            || !absent(id)
            || !matches!(node.kind, Kind::VStack | Kind::Text | Kind::Button)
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
    let mut result = Vec::new();
    for list_id in lists {
        let Some(list) = engine.node(list_id) else {
            continue;
        };
        let Some(old_list) = previous.get(&list_id) else {
            continue;
        };
        let Some(old_document) = old_list.children.first().and_then(|id| previous.get(id)) else {
            continue;
        };
        let Some(document) = list.children.first().and_then(|id| engine.node(*id)) else {
            continue;
        };
        let mut spare: HashMap<Vec<(u8, usize)>, Vec<Vec<u32>>> = HashMap::new();
        for row in &old_document.children {
            let (mut ids, mut shape) = (Vec::new(), Vec::new());
            if tree(
                *row,
                &|id| previous.get(&id).map(AsRef::as_ref),
                &|id| engine.node(id).is_none(),
                &mut ids,
                &mut shape,
            ) {
                spare.entry(shape).or_default().push(ids);
            }
        }
        for row in &document.children {
            let (mut ids, mut shape) = (Vec::new(), Vec::new());
            if tree(
                *row,
                &|id| engine.node(id),
                &|id| !previous.contains_key(&id),
                &mut ids,
                &mut shape,
            ) {
                if let Some(old) = spare.get_mut(&shape).and_then(Vec::pop) {
                    result.extend(old.into_iter().zip(ids));
                }
            }
        }
    }
    result
}
