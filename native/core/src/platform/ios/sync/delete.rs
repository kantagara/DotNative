//! Sync phase 2: release the views of removed nodes and forget their cached
//! state. Views of rows the pool parks are kept; evicted ones are released.
use super::super::*;
use crate::platform::row_recycling::Recycling;

impl NativeRegistry {
    pub(super) fn delete(
        &mut self,
        engine: &Engine,
        delta: &crate::PresentDelta,
        recycling: &Recycling,
    ) {
        // Parked views leave the pool: evicted ones (and, on a full present,
        // which evicts everything, any that remain).
        let mut evicted = recycling.evicted.clone();
        if delta.full {
            evicted.extend(self.parked.keys().copied());
        }
        for id in evicted {
            self.release_parked(id);
        }
        // Recycled rows already moved their view to the new id, so a removed id
        // only has a view to release when it was not recycled.
        let removed: Vec<u32> = if delta.full {
            self.views
                .keys()
                .copied()
                .filter(|id| engine.node(*id).is_none())
                .collect()
        } else {
            delta
                .removed
                .iter()
                .copied()
                .filter(|id| self.views.contains_key(id) && engine.node(*id).is_none())
                .collect()
        };
        for id in removed {
            if self.pool.holds(id) {
                self.park(id, recycling.parked_roots.contains(&id));
                continue;
            }
            controls::remove(id);
            if let Some((name, child)) = self.hosted.remove(&id) {
                crate::platform_view::detach(id, &name, Retained::as_ptr(&child).cast());
                child.removeFromSuperview();
            }
            if let Some(view) = self.views.remove(&id) {
                view.removeFromSuperview();
                accessibility::forget(&view);
            }
        }
        if delta.full {
            self.applied.retain(|id, _| engine.node(*id).is_some());
            self.backgrounds.retain(|id, _| engine.node(*id).is_some());
            self.frames.retain(|id, _| engine.node(*id).is_some());
            self.scroll_insets
                .retain(|id, _| engine.node(*id).is_some());
        } else {
            for id in &delta.removed {
                self.applied.remove(id);
                self.backgrounds.remove(id);
                self.frames.remove(id);
                self.scroll_insets.remove(id);
            }
        }
    }

    /// Keeps the view of a removed node for a later row: moves it (with what
    /// `rebind` moves) out of the live maps. Only the root of a parked row tree
    /// leaves its parent, the descendants stay attached inside it; the tree is
    /// then out of the window, hit testing and the accessibility tree.
    fn park(&mut self, id: u32, root: bool) {
        let Some(view) = self.views.remove(&id) else {
            return;
        };
        if root {
            view.removeFromSuperview();
        }
        let parked = ParkedView {
            view,
            background: self.backgrounds.remove(&id),
            hosted: self.hosted.remove(&id),
        };
        self.parked.insert(id, parked);
    }

    /// Destroys a parked view like `delete` destroys a removed one.
    fn release_parked(&mut self, id: u32) {
        let Some(parked) = self.parked.remove(&id) else {
            return;
        };
        controls::remove(id);
        if let Some((name, child)) = parked.hosted {
            crate::platform_view::detach(id, &name, Retained::as_ptr(&child).cast());
            child.removeFromSuperview();
        }
        parked.view.removeFromSuperview();
        accessibility::forget(&parked.view);
    }
}
