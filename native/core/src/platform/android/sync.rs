//! One synchronisation pass: brings the native views in line with the
//! committed model. The phases run in a fixed order that the host relies on:
//! rebind recycled rows (reviving parked ones), park and delete, create and configure each node, attach and
//! order children, frames, then lists, navigation and modals.
//! Every JNI call below runs on the Activity main thread (the engine owner).
mod children;
mod configure;
mod content;
mod create;
mod delete;
mod frames;
mod images;
mod post_layout;
mod rebind;
mod widgets;

use super::{context, Registry, VM};
use crate::platform::row_recycling::Recycling;
use crate::{
    engine::{Frame, NodeTree, Scene},
    Error, Node, PresentDelta, Result,
};

/// Whether `n` is a virtual list or the document node that holds its rows.
/// Their children are managed by `NativeHost.virtualList`, not attached directly.
fn is_virtual_parent(e: &Scene, id: u32, n: &Node) -> bool {
    n.virtual_list
        || e.parent(id)
            .and_then(|parent| e.node(parent))
            .is_some_and(|parent| parent.virtual_list && parent.children.first() == Some(&id))
}

impl Registry {
    /// Brings the native views in line with `e`. A full delta visits every node;
    /// otherwise each phase visits only the ids the delta names. A node that is
    /// not in `created` or `changed` is pointer-identical to `self.applied`, and
    /// one that is not in `created` or `moved` has the frame cached in
    /// `self.frames`, so skipping it is exact.
    pub(super) fn sync(
        &mut self,
        e: &Scene,
        delta: &PresentDelta,
        recycling: &Recycling,
    ) -> Result<()> {
        // created and changed are disjoint; together they are the nodes whose
        // fields (or whole view) need work.
        let touched: Vec<u32> = if delta.full {
            e.nodes().map(|(id, _)| id).collect()
        } else {
            delta
                .created
                .iter()
                .chain(delta.changed.iter())
                .copied()
                .collect()
        };
        // Frames are read before any native mutation, as before.
        let frames: Vec<(u32, Frame)> = if delta.full {
            e.nodes()
                .map(|(id, _)| e.frame(id).map(|f| (id, f)))
                .collect::<Result<_>>()?
        } else {
            delta
                .created
                .iter()
                .chain(delta.moved.iter())
                .map(|id| e.frame(*id).map(|f| (*id, f)))
                .collect::<Result<_>>()?
        };
        let rebound = self.rebind_views(e, delta, recycling);
        let b = self.bridge.clone();
        let vm = VM.get().ok_or(Error::Tree("Android VM unavailable"))?;
        context("sync", 0);
        let mut env = vm.get_env()?;
        self.delete_views(&mut env, &b, e, delta, recycling)?;
        self.check_capacity(e, delta)?;
        for &id in &touched {
            let Some(n) = e.node(id) else { continue };
            let mount = self.needs_mount(id, n, &rebound);
            env.with_local_frame(16, |env| -> Result<()> {
                context("sync", id);
                self.create_view(env, &b, id, n)?;
                self.configure_node(env, &b, id, n)?;
                if mount {
                    self.mount_view(env, &b, id, n)?;
                }
                Ok(())
            })?;
            if mount {
                self.mounted.insert(id, n.platform_view.to_string());
            }
        }
        self.sync_image_fit(&mut env, &b, e, &touched)?;
        self.sync_image_tint(&mut env, &b, e, &touched)?;
        self.sync_children(&mut env, &b, e, &touched)?;
        self.sync_paint_order(&mut env, &b, e, &touched)?;
        self.sync_root(&mut env, &b, e)?;
        let grown = self.grown(&frames);
        self.sync_frames(&mut env, &b, frames)?;
        self.sync_images(&mut env, &b, e, &touched, &grown)?;
        let lists = Self::lists_to_sync(e, delta);
        self.sync_virtual_lists(&mut env, &b, e, &lists)?;
        let hosts = Self::navigations_to_sync(e, delta);
        self.sync_navigation(&mut env, &b, e, &hosts)?;
        self.sync_back_interception(&mut env, &b, e, &hosts)?;
        self.sync_modals(&mut env, &b, e, &touched)?;
        self.sync_native_controls(&mut env, e, delta, &touched)?;
        self.root = e.root();
        self.applied = e.presentation_nodes();
        #[cfg(debug_assertions)]
        self.check_invariants(e);
        Ok(())
    }
    /// Debug safety net: after any sync the adapter state must agree with the
    /// engine for every node, whichever path ran. Logs instead of panicking
    /// because a panic would unwind through JNI.
    #[cfg(debug_assertions)]
    fn check_invariants(&self, e: &Scene) {
        // Keep debug builds usable on large trees.
        if e.node_count() > 4096 {
            return;
        }
        let mut bad = Vec::new();
        for (id, _) in e.nodes() {
            if !self.views.contains_key(&id) {
                bad.push(format!("node {id} has no view"));
            }
            if e.frame(id).ok().as_ref() != self.frames.get(&id) {
                bad.push(format!("node {id} frame cache differs from the engine"));
            }
        }
        for id in self.views.keys() {
            if e.node(*id).is_none() {
                bad.push(format!("view {id} outlived its node"));
            }
        }
        if self.parked.len() != self.pool.len() {
            bad.push(format!(
                "{} parked views but the pool holds {}",
                self.parked.len(),
                self.pool.len()
            ));
        }
        for id in self.parked.keys() {
            if !self.pool.holds(*id) {
                bad.push(format!("parked view {id} is not held by the pool"));
            }
            if e.node(*id).is_some() || self.views.contains_key(id) || self.mounted.contains_key(id)
            {
                bad.push(format!("parked view {id} is also live"));
            }
        }
        if !bad.is_empty() {
            super::log(
                super::LOG_ERROR,
                &format!("incremental sync invariant violated: {}", bad.join("; ")),
            );
        }
    }
}
