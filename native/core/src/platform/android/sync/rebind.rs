//! Phase 1: views of recycled rows move to their new ids.
use crate::engine::{NodeTree, Scene};
use crate::platform::android::{controls, Registry};
use crate::platform::row_recycling::Recycling;
use crate::PresentDelta;
use std::collections::HashSet;

impl Registry {
    /// Rebinds views, mounted names and event bindings for recycled rows and
    /// returns the new ids of rebound platform views. The view of `old` is
    /// live (the row left in this commit) or parked (it left earlier). Either
    /// way `new` is afterwards a created node whose view happens to exist: it
    /// is configured completely, framed and ordered by the normal phases, and
    /// its root attached by the virtual list.
    pub(super) fn rebind_views(
        &mut self,
        e: &Scene,
        delta: &PresentDelta,
        recycling: &Recycling,
    ) -> HashSet<u32> {
        let mut rebound = HashSet::new();
        for &(old, new) in &recycling.transfers {
            let taken = match self.views.remove(&old) {
                Some(view) => Some((view, self.mounted.remove(&old))),
                None => self.parked.remove(&old).map(|p| (p.view, p.mounted)),
            };
            if let Some((view, mounted)) = taken {
                self.views.insert(new, view);
                if let Some(name) = mounted {
                    self.mounted.insert(new, name);
                    rebound.insert(new);
                }
                crate::events::rebind(old, new);
                controls::rebind(old, new);
            }
        }
        // Bindings only go stale when a node disappears; a parked view keeps its
        // binding until it is revived (`events::rebind` re-keys it) or evicted.
        if delta.full || !delta.removed.is_empty() || !recycling.evicted.is_empty() {
            let pool = &self.pool;
            crate::events::retain_bindings(|id| e.node(id).is_some() || pool.holds(id));
        }
        rebound
    }
}
