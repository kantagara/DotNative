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
use crate::platform::apple::transaction::NoLayerAnimations;

impl NativeRegistry {
    /// Fully synchronize an independently driven UIKit registry after a successful flush.
    /// Leaves queued control actions for the caller. Application hosts use the incremental
    /// presenter, which also applies accessibility and dispatches those actions.
    pub fn sync(&mut self, engine: &Engine) -> Result<()> {
        let delta = crate::PresentDelta::full();
        let visit = delta::Visit::new(engine, &delta);
        let recycling = self.pool.plan(&self.applied, engine, &delta);
        self.sync_delta(engine, &delta, &visit, &recycling)
    }

    /// Call only after Engine::flush succeeds. Returns before UIKit draws the
    /// run-loop frame. Objective-C exceptions remain fatal, not rollback events.
    /// A full delta visits every node; otherwise each phase visits the ids in
    /// `visit` (see `delta.rs`). `recycling` holds the row transfers, parks and
    /// evictions of this commit.
    pub(super) fn sync_delta(
        &mut self,
        engine: &Engine,
        delta: &crate::PresentDelta,
        visit: &delta::Visit,
        recycling: &crate::platform::row_recycling::Recycling,
    ) -> Result<()> {
        // Preflight every fallible engine lookup before touching presentation.
        let frames: Vec<_> = visit
            .touched
            .iter()
            .map(|id| engine.frame(*id).map(|f| (*id, f)))
            .collect::<Result<_>>()?;
        let navigations = visit.navigations(engine, delta.full, &self.nav_busy);
        let content = visit.content_ids(engine, delta.full, &navigations);
        autoreleasepool(|_| {
            let _transaction = NoLayerAnimations::new();
            self.rebind(engine, delta, recycling);
            self.delete(engine, delta, recycling);
            self.create_and_configure(engine, visit, &content);
            self.attach_children(engine, delta, visit);
            self.apply_frames(engine, frames);
            self.configure_contents(engine, visit, &content);
            for id in &visit.configure {
                let node = engine.node(*id).expect("configure ids are live");
                gestures::sync(
                    *id,
                    &self.views[id],
                    self.applied.get(id).map(|old| &**old),
                    node,
                    self.mtm,
                );
            }
            drop(_transaction);
            self.post_layout(engine, delta, visit, &navigations);
        });
        #[cfg(debug_assertions)]
        self.assert_in_sync(engine);
        Ok(())
    }

    /// Debug self-check after every sync: the registry mirrors the committed
    /// tree exactly, which is what an incremental sync must preserve.
    #[cfg(debug_assertions)]
    fn assert_in_sync(&self, engine: &Engine) {
        let mut live = 0;
        for (id, _) in engine.nodes() {
            live += 1;
            assert!(self.views.contains_key(&id), "node {id} has no view");
            assert_eq!(
                self.frames.get(&id),
                engine.frame(id).ok().as_ref(),
                "stale frame cache for node {id}"
            );
        }
        assert_eq!(self.views.len(), live, "a view outlived its node");
        assert_eq!(
            self.parked.len(),
            self.pool.len(),
            "parked views differ from the pool"
        );
        for id in self.parked.keys() {
            assert!(self.pool.holds(*id), "parked view {id} is not in the pool");
            assert!(engine.node(*id).is_none(), "parked node {id} is live");
        }
        assert_eq!(self.frames.len(), live, "a frame entry outlived its node");
        assert_eq!(self.applied.len(), live, "applied snapshot size");
    }
}
