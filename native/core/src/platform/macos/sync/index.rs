use super::*;
use crate::accessibility::has_semantics;

/// A virtual list row's recycled cell view and the document node it belongs to.
pub(super) struct RowHost {
    pub(super) document: u32,
    pub(super) cell: Retained<NSView>,
}

/// Small persistent indexes that stand in for "filter every node by kind or
/// flag" scans. They are rebuilt on a full present and otherwise maintained
/// from the delta (see `Registry::update_index`).
#[derive(Default)]
pub(in crate::platform::macos) struct Index {
    /// Virtual list rows by row id. Maintained by `attach_row_cells`; entries of
    /// removed rows are dropped by `update_index`.
    pub(super) row_hosts: HashMap<u32, RowHost>,
    /// Nodes that carry accessibility semantics or actions.
    pub(in crate::platform::macos) semantic: HashSet<u32>,
    /// NavigationHeader nodes.
    pub(super) headers: HashSet<u32>,
    /// Presented modal hosts that found no window to attach to; retried on
    /// every present until they do.
    pub(in crate::platform::macos) modal_retry: HashSet<u32>,
    /// Navigation nodes whose page change waits for a running animation.
    pub(in crate::platform::macos) navigation_pending: HashSet<u32>,
}

impl Index {
    fn track(&mut self, id: u32, node: &Node) {
        fn set(ids: &mut HashSet<u32>, id: u32, member: bool) {
            if member {
                ids.insert(id);
            } else {
                ids.remove(&id);
            }
        }
        set(&mut self.semantic, id, has_semantics(node));
        set(&mut self.headers, id, node.kind == Kind::NavigationHeader);
    }

    fn forget(&mut self, id: u32) {
        self.semantic.remove(&id);
        self.headers.remove(&id);
        self.modal_retry.remove(&id);
        self.navigation_pending.remove(&id);
        self.row_hosts.remove(&id);
    }

    /// The cell `id` is mounted in when it is a row of a virtual list.
    pub(super) fn host(&self, engine: &Engine, id: u32) -> Option<&RowHost> {
        self.row_hosts
            .get(&id)
            .filter(|host| engine.parent(id) == Some(host.document))
    }

    pub(super) fn is_row(&self, engine: &Engine, id: u32) -> bool {
        self.host(engine, id).is_some()
    }
}

impl Registry {
    /// Brings the indexes in line with the committed tree. Runs before
    /// accessibility planning, which reads `semantic`.
    pub(in crate::platform::macos) fn update_index(
        &mut self,
        engine: &Engine,
        delta: &PresentDelta,
    ) {
        let index = &mut self.index;
        if delta.full {
            index.semantic.clear();
            index.headers.clear();
            for (id, node) in engine.nodes() {
                index.track(id, node);
            }
            index.modal_retry.retain(|id| engine.node(*id).is_some());
            index
                .navigation_pending
                .retain(|id| engine.node(*id).is_some());
            // `attach_row_cells` rebuilds the rows of every list.
            index.row_hosts.clear();
            return;
        }
        for id in &delta.removed {
            index.forget(*id);
        }
        for id in delta.created.iter().chain(delta.changed.iter()) {
            if let Some(node) = engine.node(*id) {
                index.track(*id, node);
            }
        }
    }

    /// Row view transfers this commit makes (see `row_recycling`). Only lists
    /// whose own node or document node changed can recycle rows.
    pub(in crate::platform::macos) fn recycled_rows(
        &self,
        engine: &Engine,
        delta: &PresentDelta,
    ) -> Vec<(u32, u32)> {
        if delta.full {
            return crate::platform::row_recycling::plan(&self.applied, engine);
        }
        crate::platform::row_recycling::plan_lists(
            &self.applied,
            engine,
            touched_lists(engine, delta),
        )
    }

    /// The ids `apply_frames` visits: nodes whose value or frame changed, and
    /// the scroll views whose document size follows a child that appeared or moved.
    pub(super) fn frame_ids(&self, engine: &Engine, delta: &PresentDelta, work: &Work) -> Vec<u32> {
        if delta.full {
            return work.touched.clone();
        }
        let mut ids: HashSet<u32> = work.touched.iter().copied().collect();
        ids.extend(delta.moved.iter().copied());
        // A parent without an entry is created in this present and already listed.
        for child in delta.created.iter().chain(delta.moved.iter()) {
            if let Some(parent) = engine.parent(*child) {
                if self
                    .entries
                    .get(&parent)
                    .is_some_and(|e| e.document.is_some())
                {
                    ids.insert(parent);
                }
            }
        }
        ids.into_iter().collect()
    }
}

/// Virtual lists whose own node or document node was created or changed (all
/// virtual lists on a full present).
pub(super) fn touched_lists(engine: &Engine, delta: &PresentDelta) -> Vec<u32> {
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
