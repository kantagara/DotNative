//! Sync phase 1: unmount a replaced root, move views of recycled rows to
//! their new ids and drop event bindings of nodes that are gone.
use super::super::*;

impl NativeRegistry {
    pub(super) fn rebind(
        &mut self,
        engine: &Engine,
        delta: &crate::PresentDelta,
        recycled: &[(u32, u32)],
    ) {
        if self.mounted_root != engine.root() {
            if let Some(old) = self.views.get(&self.mounted_root) {
                old.removeFromSuperview();
            }
        }
        for (old, new) in recycled.iter().copied() {
            if let Some(view) = self.views.remove(&old) {
                accessibility::rebind(&view, new);
                self.views.insert(new, view);
                if let Some(background) = self.backgrounds.remove(&old) {
                    self.backgrounds.insert(new, background);
                }
                if let Some((name, child)) = self.hosted.remove(&old) {
                    crate::platform_view::rebind(old, new, &name, Retained::as_ptr(&child).cast());
                    self.hosted.insert(new, (name, child));
                }
                crate::events::rebind(old, new);
            }
        }
        // Bindings (a few per recycled row) only go stale when a node is removed.
        if delta.full || !delta.removed.is_empty() {
            crate::events::retain_bindings(|id| engine.node(id).is_some());
        }
    }
}
