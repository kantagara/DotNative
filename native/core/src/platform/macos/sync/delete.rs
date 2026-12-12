use super::*;

impl Registry {
    /// Drops the views of nodes the committed tree no longer contains, except
    /// the rows the pool parks (moved out of `entries`, roots detached), and
    /// destroys the parked views the pool evicts.
    pub(super) fn delete(&mut self, engine: &Engine, delta: &PresentDelta, recycling: &Recycling) {
        self.dropped_views.clear();
        // Runs after `RowPool::plan`; a revived view's binding was re-keyed by `rebind`.
        let pool = &self.pool;
        let live = |id: u32| engine.node(id).is_some() || pool.holds(id);
        if delta.full {
            crate::events::retain_bindings(live);
            self.entries.retain(|id, e| {
                if engine.node(*id).is_some() {
                    true
                } else {
                    e.destroy(*id);
                    false
                }
            });
            // A full present empties the pool; its views go with it.
            for (id, mut e) in self.parked.drain() {
                e.destroy(id);
            }
            self.frames.retain(|id, _| engine.node(*id).is_some());
            self.navigation.retain(|id, _| engine.node(*id).is_some());
            return;
        }
        // Row recycling already moved the entries of recycled ids, so those are absent here.
        if !delta.removed.is_empty() || !recycling.evicted.is_empty() {
            crate::events::retain_bindings(live);
        }
        for id in &delta.removed {
            self.frames.remove(id);
            self.navigation.remove(id);
            if pool.holds(*id) {
                // Parked: the view and its accessibility state stay as they are.
                if let Some(e) = self.entries.remove(id) {
                    self.parked.insert(*id, e);
                }
            } else if let Some(mut e) = self.entries.remove(id) {
                self.dropped_views.extend(accessibility::state_keys(&e));
                e.destroy(*id);
            }
        }
        // The descendants of a parked root stay attached inside it.
        for root in &recycling.parked_roots {
            if let Some(e) = self.parked.get(root) {
                e.view.removeFromSuperview();
            }
        }
        for id in &recycling.evicted {
            if let Some(mut e) = self.parked.remove(id) {
                self.dropped_views.extend(accessibility::state_keys(&e));
                e.destroy(*id);
            }
        }
    }
}
