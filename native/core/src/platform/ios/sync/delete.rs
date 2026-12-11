//! Sync phase 2: release the views of removed nodes and forget their cached state.
use super::super::*;

impl NativeRegistry {
    pub(super) fn delete(&mut self, engine: &Engine) {
        let removed: Vec<u32> = self
            .views
            .keys()
            .copied()
            .filter(|id| engine.node(*id).is_none())
            .collect();
        for id in removed {
            controls::remove(id);
            if let Some((name, child)) = self.hosted.remove(&id) {
                crate::platform_view::detach(id, &name, Retained::as_ptr(&child).cast());
                child.removeFromSuperview();
            }
            if let Some(view) = self.views.remove(&id) {
                view.removeFromSuperview();
            }
        }
        self.applied.retain(|id, _| engine.node(*id).is_some());
        self.backgrounds.retain(|id, _| engine.node(*id).is_some());
        self.frames.retain(|id, _| engine.node(*id).is_some());
    }
}
