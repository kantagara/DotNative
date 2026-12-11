use super::*;

impl Registry {
    /// Drops the views of nodes the committed tree no longer contains.
    pub(super) fn delete(&mut self, engine: &Engine) {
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
    }
}
