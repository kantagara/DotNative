//! `Registry::sync`: brings the native view tree in line with the committed
//! engine tree. Each phase lives in its own file under `sync/` and runs in the
//! order listed here; the order is load-bearing.
//!
//! Every phase visits a list of node ids: all nodes on a full present, else the
//! ids the `PresentDelta` names (see `Work`). A node outside `created` and
//! `changed` is pointer-identical to `Registry::applied` and one outside
//! `created` and `moved` has the frame cached in `Registry::frames`, so a phase
//! whose inputs are the node and its frame has nothing to do for it. Phases
//! with other inputs (rows, scroll documents, navigation, chrome) say which.
mod children;
mod chrome;
mod configure;
mod create;
mod delete;
mod frames;
mod index;
mod rebind;
mod visual;
use super::*;
use crate::platform::row_recycling::Recycling;
use crate::PresentDelta;
pub(super) use index::Index;

/// The ids each phase visits for one present.
struct Work {
    /// Created or changed nodes (every node on a full present): the nodes whose
    /// own value differs from `applied`.
    touched: Vec<u32>,
}

impl Work {
    fn new(engine: &Engine, delta: &PresentDelta) -> Self {
        let touched = if delta.full {
            engine.nodes().map(|(id, _)| id).collect()
        } else {
            delta
                .created
                .iter()
                .chain(delta.changed.iter())
                .copied()
                .collect()
        };
        Self { touched }
    }
}

impl Registry {
    pub(super) fn sync(
        &mut self,
        engine: &Engine,
        delta: &PresentDelta,
        recycling: &Recycling,
    ) -> Result<()> {
        let work = Work::new(engine, delta);
        let frame_ids = self.frame_ids(engine, delta, &work);
        let frames: Vec<_> = frame_ids
            .iter()
            .map(|id| engine.frame(*id).map(|f| (*id, f)))
            .collect::<Result<_>>()?;
        autoreleasepool(|_| -> Result<()> {
            let _transaction = NoAnimations::new();
            self.rebind(engine, recycling);
            self.delete(engine, delta, recycling);
            for id in &work.touched {
                let Some(n) = engine.node(*id) else { continue };
                if !self.create_entry(*id, n) {
                    continue;
                }
                self.configure_entry(*id, n);
            }
            self.attach_row_cells(engine, delta)?;
            self.detach_removed_children(engine, delta);
            self.attach_children(engine, &work.touched);
            self.order_children(engine, &work.touched);
            self.attach_root(engine);
            let moved = self.apply_frames(engine, frames);
            self.sync_window_chrome(engine);
            self.root = engine.root();
            // A node's layer work depends on its own value and on whether it
            // moved, never on its parent, so created, changed and moved nodes
            // are the complete set (see `layer_needs_sync`).
            let visual: Vec<u32> = if delta.full {
                work.touched.clone()
            } else {
                let mut ids: HashSet<u32> = work.touched.iter().copied().collect();
                ids.extend(moved.iter().copied());
                ids.into_iter().collect()
            };
            self.sync_enabled_and_visibility(engine, &visual, &moved);
            self.sync_layers(engine, &visual, &moved);
            self.sync_gestures(engine, &work.touched);
            self.applied = engine.presentation_nodes();
            Ok(())
        })?;
        self.sync_navigation(engine, delta, &work.touched);
        modal::sync(
            &mut self.sheets,
            &mut self.index.modal_retry,
            engine,
            delta,
            &work.touched,
            &self.entries,
            &self.host,
            self.mtm,
        );
        #[cfg(debug_assertions)]
        self.assert_consistent(engine);
        Ok(())
    }

    /// Debug safety net: the per-node caches agree with the committed tree.
    #[cfg(debug_assertions)]
    fn assert_consistent(&self, engine: &Engine) {
        let mut live = 0;
        for (id, _) in engine.nodes() {
            live += 1;
            assert!(self.entries.contains_key(&id), "node {id} without a view");
            let frame = engine.frame(id).ok();
            assert_eq!(
                self.frames.get(&id),
                frame.as_ref(),
                "stale frame cache for node {id}"
            );
        }
        assert_eq!(self.entries.len(), live, "views for removed nodes");
        assert_eq!(
            self.parked.len(),
            self.pool.len(),
            "parked views differ from the row pool"
        );
        for id in self.parked.keys() {
            assert!(
                self.pool.holds(*id),
                "parked view {id} not held by the pool"
            );
            assert!(engine.node(*id).is_none(), "parked view of live node {id}");
        }
        assert_eq!(self.frames.len(), live, "frames for removed nodes");
        for (id, host) in &self.index.row_hosts {
            assert!(engine.node(*id).is_some(), "row host for removed node {id}");
            if let Ok(f) = engine.frame(*id) {
                let cell = host.cell.frame();
                assert_eq!(
                    (
                        cell.origin.x,
                        cell.origin.y,
                        cell.size.width,
                        cell.size.height
                    ),
                    (f.x as f64, f.y as f64, f.width as f64, f.height as f64),
                    "row {id} cell frame differs from the row's frame"
                );
            }
        }
    }
}
