//! What changed in the committed tree since the previous present, so platform
//! adapters can loop over the delta instead of every node.

use super::{build::Built, Engine, Model, Node};
use crate::ids::{IdMap, IdSet};
use std::sync::Arc;

/// What changed in the committed tree since the previous successful present.
#[derive(Clone, Debug, Default)]
pub struct PresentDelta {
    /// Treat everything as changed and do a full sync; the id sets are empty.
    pub full: bool,
    /// Live nodes that did not exist at the previous present.
    pub created: IdSet,
    /// Ids that existed at the previous present and no longer exist.
    pub removed: IdSet,
    /// Live nodes that existed at the previous present and whose node value was
    /// replaced (a different `Arc<Node>`; child and paint order changes live in `Node`).
    pub changed: IdSet,
    /// Live nodes that existed at the previous present and whose layout frame
    /// (`Engine::frame`: parent-relative x, y, width, height) differs. Created
    /// nodes are not listed here; they always need a frame.
    pub moved: IdSet,
}

impl PresentDelta {
    /// A delta that asks for a full resync.
    pub fn full() -> Self {
        Self {
            full: true,
            ..Self::default()
        }
    }
    /// Adds the delta of a later commit, so that both can be presented at once.
    pub(crate) fn merge(&mut self, later: Self) {
        if self.full || later.full {
            *self = Self::full();
            return;
        }
        for id in later.removed {
            self.changed.remove(&id);
            self.moved.remove(&id);
            // A node that came and went between two presents was never shown.
            if !self.created.remove(&id) {
                self.removed.insert(id);
            }
        }
        let shown = |id: &u32| !self.created.contains(id);
        self.changed.extend(later.changed.into_iter().filter(shown));
        self.moved.extend(later.moved.into_iter().filter(shown));
        // Ids are never used twice, so a created node cannot be one that was removed before.
        self.created.extend(later.created);
    }
    /// Nothing changed (and no full sync is requested).
    pub fn is_empty(&self) -> bool {
        !self.full
            && self.created.is_empty()
            && self.removed.is_empty()
            && self.changed.is_empty()
            && self.moved.is_empty()
    }
    /// Every live node that needs work: created, changed or moved, each once.
    pub fn touched(&self) -> impl Iterator<Item = u32> + '_ {
        self.created
            .iter()
            .chain(self.changed.iter())
            .chain(self.moved.iter().filter(|id| !self.changed.contains(id)))
            .copied()
    }
}

type FrameBits = [f32; 4];

/// Accumulation of commits since the last `take_present_delta`.
pub(super) struct PresentState {
    /// O(1) snapshot of the model at the last take.
    presented: crate::ids::SharedIdMap<Arc<Node>>,
    /// Union of `Changes::ids` of every commit since the last take.
    pending_ids: IdSet,
    /// Nodes whose frame changed in a layout commit, with the frame the first
    /// such commit replaced (the frame at the last take unless created since).
    pending_moved: IdMap<FrameBits>,
    pending_full: bool,
    /// Frames of every node at the last take (tests cross-check the pending delta).
    #[cfg(test)]
    presented_frames: IdMap<FrameBits>,
}

impl PresentState {
    pub(super) fn new() -> Self {
        Self {
            presented: crate::ids::SharedIdMap::default(),
            pending_ids: IdSet::default(),
            pending_moved: IdMap::default(),
            pending_full: true,
            #[cfg(test)]
            presented_frames: IdMap::default(),
        }
    }
    #[cfg(test)]
    pub(super) fn pending_len(&self) -> usize {
        self.pending_ids.len() + self.pending_moved.len()
    }
    fn reset_pending(&mut self, full: bool) {
        self.pending_ids.clear();
        self.pending_moved.clear();
        self.pending_full = full;
    }
}

fn bits(layout: &taffy::Layout) -> FrameBits {
    [
        layout.location.x,
        layout.location.y,
        layout.size.width,
        layout.size.height,
    ]
}

impl Engine {
    /// The delta accumulated since the previous call; resets the accumulation.
    /// The first call, and any call after `invalidate_presentation`, is full.
    pub fn take_present_delta(&mut self) -> PresentDelta {
        let delta = self.pending_delta();
        self.present.presented = self.model.nodes.clone();
        self.present.reset_pending(false);
        #[cfg(test)]
        {
            self.present.presented_frames = self
                .ids
                .keys()
                .filter_map(|id| Some((*id, self.layout_bits(*id)?)))
                .collect();
        }
        delta
    }

    /// Makes the next delta full (a present failed halfway, or the adapter
    /// saw an event that invalidates its own state).
    pub fn invalidate_presentation(&mut self) {
        self.present.reset_pending(true);
    }

    fn layout_bits(&self, id: u32) -> Option<FrameBits> {
        self.ids.get(&id).map(|node| bits(self.tree.layout(*node)))
    }

    /// Classifies pending ids without consuming them.
    fn pending_delta(&self) -> PresentDelta {
        let state = &self.present;
        if state.pending_full {
            return PresentDelta::full();
        }
        let mut delta = PresentDelta::default();
        for id in &state.pending_ids {
            match (state.presented.get(id), self.model.nodes.get(id)) {
                (None, Some(_)) => {
                    delta.created.insert(*id);
                }
                (Some(_), None) => {
                    delta.removed.insert(*id);
                }
                (Some(old), Some(new)) if !Arc::ptr_eq(old, new) => {
                    delta.changed.insert(*id);
                }
                _ => {}
            }
        }
        for (id, old) in &state.pending_moved {
            // A node that moved and moved back is not reported.
            if state.presented.contains_key(id)
                && self.layout_bits(*id).is_some_and(|now| now != *old)
            {
                delta.moved.insert(*id);
            }
        }
        delta
    }

    /// Records a presentation-only commit. Called before the model is replaced.
    pub(super) fn note_presentation_commit(&mut self, model: &Model, ids: &IdSet, full: bool) {
        let full = full || self.model_forces_full(model);
        self.note_commit(model, ids, full, IdMap::default());
    }

    /// Records a layout commit. Called before `swap_generation` while both the
    /// active tree and the candidate are available.
    pub(super) fn note_layout_commit(
        &mut self,
        model: &Model,
        built: &Built,
        ids: &IdSet,
        full: bool,
    ) {
        let structural =
            full || self.model_forces_full(model) || self.context.as_ref() != Some(&built.context);
        // Debug builds always walk so every test fixture validates the rule.
        let walk = !structural
            && model.root != 0
            && (cfg!(debug_assertions) || !self.present.pending_full);
        let moved = if walk {
            self.moved_frames(model, built)
        } else {
            IdMap::default()
        };
        #[cfg(debug_assertions)]
        if walk {
            self.assert_moved_complete(built, &moved);
        }
        self.note_commit(model, ids, structural, moved);
    }

    fn model_forces_full(&self, model: &Model) -> bool {
        model.root != self.model.root
            || model.font_revision != self.model.font_revision
            || model.base_flow != self.model.base_flow
    }

    fn note_commit(&mut self, model: &Model, ids: &IdSet, full: bool, moved: IdMap<FrameBits>) {
        if full {
            self.present.reset_pending(true);
            return;
        }
        if self.present.pending_full {
            return;
        }
        self.present.pending_ids.extend(ids.iter().copied());
        for (id, old) in moved {
            self.present.pending_moved.entry(id).or_insert(old);
        }
        let limit = 2 * model.nodes.len() + 1024;
        if self.present.pending_ids.len() + self.present.pending_moved.len() > limit {
            self.present.reset_pending(true);
        }
    }

    /// Nodes in both trees whose frame differs, with their active frame. Walks
    /// changed paths plus subtrees under nodes whose size changed: child frames
    /// are parent-relative, so an unchanged subtree under an unchanged-size node
    /// keeps them. Nodes new to the active tree are skipped but descended into.
    fn moved_frames(&self, model: &Model, built: &Built) -> IdMap<FrameBits> {
        let mut changed_paths = IdSet::default();
        for id in &built.since_active {
            let mut current = *id;
            while model.nodes.contains_key(&current) && changed_paths.insert(current) {
                match model.parents.get(&current) {
                    Some(parent) => current = *parent,
                    None => break,
                }
            }
        }
        let mut moved = IdMap::default();
        let mut pending = vec![model.root];
        while let Some(id) = pending.pop() {
            let next = built.ids.get(&id).map(|n| built.tree.layout(*n));
            let active = self.ids.get(&id).map(|n| self.tree.layout(*n));
            let descend = match (active, next) {
                (Some(active), Some(next)) => {
                    if bits(active) != bits(next) {
                        moved.insert(id, bits(active));
                    }
                    changed_paths.contains(&id) || active.size != next.size
                }
                _ => true,
            };
            if descend {
                pending.extend(model.nodes[&id].children.iter().copied());
            }
        }
        moved
    }

    /// Self-check: the incremental walk must equal a full frame diff.
    #[cfg(debug_assertions)]
    fn assert_moved_complete(&self, built: &Built, moved: &IdMap<FrameBits>) {
        let mut full: Vec<u32> = built
            .ids
            .iter()
            .filter_map(|(id, next)| {
                let active = self.ids.get(id)?;
                let (a, n) = (self.tree.layout(*active), built.tree.layout(*next));
                (bits(a) != bits(n)).then_some(*id)
            })
            .collect();
        let mut walked: Vec<u32> = moved.keys().copied().collect();
        full.sort_unstable();
        walked.sort_unstable();
        debug_assert_eq!(
            walked, full,
            "incremental moved walk differs from the full frame diff"
        );
    }

    /// Tests: end of every commit. With `auto_present` the engine presents
    /// (discarding the delta) whenever it is full, so later commits are checked.
    #[cfg(test)]
    pub(super) fn check_commit(&mut self) {
        if self.auto_present && self.present.pending_full {
            self.take_present_delta();
        } else {
            self.check_pending();
        }
    }

    /// Tests: the pending delta must equal a full diff against the last present.
    /// Runs at the end of every commit.
    #[cfg(test)]
    pub(super) fn check_pending(&self) {
        let state = &self.present;
        if state.pending_full {
            return;
        }
        let delta = self.pending_delta();
        let now = &self.model.nodes;
        let created: IdSet = now
            .keys()
            .filter(|id| !state.presented.contains_key(*id))
            .copied()
            .collect();
        let removed: IdSet = state
            .presented
            .keys()
            .filter(|id| !now.contains_key(*id))
            .copied()
            .collect();
        let changed: IdSet = now
            .iter()
            .filter(|(id, node)| {
                state
                    .presented
                    .get(*id)
                    .is_some_and(|old| !Arc::ptr_eq(old, node))
            })
            .map(|(id, _)| *id)
            .collect();
        let moved: IdSet = now
            .keys()
            .filter(|id| {
                state
                    .presented_frames
                    .get(id)
                    .is_some_and(|old| self.layout_bits(**id).is_some_and(|n| n != *old))
            })
            .copied()
            .collect();
        assert_eq!(delta.created, created, "created");
        assert_eq!(delta.removed, removed, "removed");
        assert_eq!(delta.changed, changed, "changed");
        assert_eq!(delta.moved, moved, "moved");
    }
}
