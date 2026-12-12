//! Sync phase 1: unmount a replaced root, move views of recycled rows to
//! their new ids and drop event bindings of nodes that are gone.
use super::super::*;
use crate::platform::row_recycling::Recycling;

/// Returns a transferred view to what `create_view` hands out, as far as the
/// configure path does not rewrite it: the node it now presents is configured
/// completely (every cache keyed by its id is empty), but some state is only
/// ever switched on by a phase and never off again.
fn reset(view: &UIView) {
    // Gestures and swipe actions enable touches on labels and images, which
    // ignore them by default; nothing switches them off again.
    let passive =
        view.downcast_ref::<UILabel>().is_some() || view.downcast_ref::<UIImageView>().is_some();
    view.setUserInteractionEnabled(!passive);
    // A swipe-row settle or any other explicit animation of the previous row
    // must not run on into the next one.
    view.layer().removeAllAnimations();
}

impl NativeRegistry {
    pub(super) fn rebind(
        &mut self,
        engine: &Engine,
        delta: &crate::PresentDelta,
        recycling: &Recycling,
    ) {
        if self.mounted_root != engine.root() {
            if let Some(old) = self.views.get(&self.mounted_root) {
                old.removeFromSuperview();
            }
        }
        for (old, new) in recycling.transfers.iter().copied() {
            // The view of `old` is live (removed by this commit) or parked by an
            // earlier one; either way it moves with the per-view map entries.
            let (view, background, hosted) = match self.parked.remove(&old) {
                Some(parked) => (Some(parked.view), parked.background, parked.hosted),
                None => (
                    self.views.remove(&old),
                    self.backgrounds.remove(&old),
                    self.hosted.remove(&old),
                ),
            };
            let Some(view) = view else { continue };
            reset(&view);
            accessibility::rebind(&view, new);
            self.views.insert(new, view);
            if let Some(background) = background {
                self.backgrounds.insert(new, background);
            }
            if let Some((name, child)) = hosted {
                crate::platform_view::rebind(old, new, &name, Retained::as_ptr(&child).cast());
                self.hosted.insert(new, (name, child));
            }
            crate::events::rebind(old, new);
        }
        // Bindings (a few per recycled row) only go stale when a node is removed
        // or a parked view is destroyed. A parked view keeps its binding until a
        // later `rebind` re-keys it.
        if delta.full || !delta.removed.is_empty() || !recycling.evicted.is_empty() {
            crate::events::retain_bindings(|id| engine.node(id).is_some() || self.pool.holds(id));
        }
    }
}
