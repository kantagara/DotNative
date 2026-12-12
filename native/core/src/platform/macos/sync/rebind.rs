use super::*;

impl Registry {
    /// Detaches the previous root and moves views that row recycling keeps to
    /// their new node ids (and re-keys events and hosted platform views).
    pub(super) fn rebind(&mut self, engine: &Engine, recycled: &[(u32, u32)]) {
        if self.root != engine.root() {
            if let Some(e) = self.entries.get(&self.root) {
                e.view.removeFromSuperview();
            }
        }
        for (old, new) in recycled.iter().copied() {
            if let Some(view) = self.entries.remove(&old) {
                if !view.hosted_type.is_empty() {
                    if let Some(child) = &view.extra {
                        crate::platform_view::rebind(
                            old,
                            new,
                            &view.hosted_type,
                            Retained::as_ptr(child).cast(),
                        );
                    }
                }
                self.entries.insert(new, view);
                crate::events::rebind(old, new);
            }
        }
    }
}
