use super::*;

impl Registry {
    /// Detaches the previous root and moves views that row recycling keeps to
    /// their new node ids (and re-keys events and hosted platform views). The
    /// view of an `old` removed by an earlier commit comes out of `parked`.
    /// The phases that follow treat `new` as a created node whose view happens
    /// to exist: `applied`, `frames` and `index` hold nothing under `new`, the
    /// accessibility plan sees the old node, and a created node's style,
    /// content, image, visibility, layer and gesture work writes every
    /// property whatever the view showed before.
    pub(super) fn rebind(&mut self, engine: &Engine, recycling: &Recycling) {
        if self.root != engine.root() {
            if let Some(e) = self.entries.get(&self.root) {
                e.view.removeFromSuperview();
            }
        }
        for (old, new) in recycling.transfers.iter().copied() {
            if let Some(view) = self
                .entries
                .remove(&old)
                .or_else(|| self.parked.remove(&old))
            {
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
