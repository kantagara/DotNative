//! Presentation sync: applies the committed engine state to UIKit in the order
//! rebind, delete, create/configure, children, frames, contents, gestures and
//! post-layout. The order is load-bearing: see the comments in each phase.
//! All calls below require the main thread, proven by `MainThreadMarker`.
mod children;
mod configure;
mod contents;
mod delete;
mod frames;
mod post;
mod rebind;
use super::*;

impl NativeRegistry {
    /// Call only after Engine::flush succeeds. Returns before UIKit draws the
    /// run-loop frame. Objective-C exceptions remain fatal, not rollback events.
    pub fn sync(&mut self, engine: &Engine) -> Result<()> {
        // Preflight every fallible engine lookup before touching presentation.
        let frames: Vec<_> = engine
            .nodes()
            .map(|(id, _)| engine.frame(id).map(|f| (id, f)))
            .collect::<Result<_>>()?;
        let virtual_parents: HashSet<u32> = engine
            .nodes()
            .filter(|(_, n)| n.virtual_list)
            // INVARIANT: the engine validated every virtual list to have exactly one child.
            .flat_map(|(id, n)| [id, n.children[0]])
            .collect();
        autoreleasepool(|_| {
            let _transaction = NoLayerAnimations::new();
            self.rebind(engine);
            self.delete(engine);
            self.create_and_configure(engine);
            self.attach_children(engine, &virtual_parents);
            self.apply_frames(engine, frames);
            self.configure_contents(engine);
            for (id, node) in engine.nodes() {
                gestures::sync(
                    id,
                    &self.views[&id],
                    self.applied.get(&id).map(|old| &**old),
                    node,
                    self.mtm,
                );
            }
            drop(_transaction);
            self.post_layout(engine);
        });
        Ok(())
    }
}
struct NoLayerAnimations;
impl NoLayerAnimations {
    fn new() -> Self {
        CATransaction::begin();
        CATransaction::setDisableActions(true);
        Self
    }
}
impl Drop for NoLayerAnimations {
    fn drop(&mut self) {
        CATransaction::commit();
    }
}
