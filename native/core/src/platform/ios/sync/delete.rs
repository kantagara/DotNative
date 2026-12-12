//! Sync phase 2: release the views of removed nodes and forget their cached state.
use super::super::*;

impl NativeRegistry {
    pub(super) fn delete(&mut self, engine: &Engine, delta: &crate::PresentDelta) {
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
}
