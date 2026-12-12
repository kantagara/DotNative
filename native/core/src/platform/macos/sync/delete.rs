use super::*;

impl Registry {
    /// Drops the views of nodes the committed tree no longer contains.
    pub(super) fn delete(&mut self, engine: &Engine, delta: &PresentDelta) {
        self.dropped_views.clear();
        if delta.full {
            crate::events::retain_bindings(|id| engine.node(id).is_some());
            self.entries.retain(|id, e| {
                if engine.node(*id).is_some() {
                    true
                } else {
                    e.release_platform_view(*id);
                    controls::release(*id);
                    e.view.removeFromSuperview();
                    false
                }
            });
            self.frames.retain(|id, _| engine.node(*id).is_some());
            self.navigation.retain(|id, _| engine.node(*id).is_some());
            return;
        }
        // Row recycling already moved the entries of recycled ids, so those are absent here.
        if !delta.removed.is_empty() {
            crate::events::retain_bindings(|id| engine.node(id).is_some());
        }
        for id in &delta.removed {
            self.frames.remove(id);
            self.navigation.remove(id);
            if let Some(mut e) = self.entries.remove(id) {
                self.dropped_views.extend(accessibility::state_keys(&e));
                e.release_platform_view(*id);
                controls::release(*id);
                e.view.removeFromSuperview();
            }
        }
    }
}
