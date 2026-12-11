//! One synchronisation pass: brings the native views in line with the
//! committed model. The phases run in a fixed order that the host relies on:
//! rebind recycled rows, delete, create and configure each node, attach and
//! order children, frames, then lists, navigation and modals.
//! Every JNI call below runs on the Activity main thread (the engine owner).
mod children;
mod configure;
mod content;
mod create;
mod delete;
mod frames;
mod post_layout;
mod rebind;
mod widgets;

use super::{context, Registry, VM};
use crate::{Engine, Error, Result};
use std::collections::HashSet;

impl Registry {
    pub(super) fn sync(&mut self, e: &Engine) -> Result<()> {
        let frames: Vec<_> = e
            .nodes()
            .map(|(id, _)| e.frame(id).map(|f| (id, f)))
            .collect::<Result<_>>()?;
        let virtual_documents: HashSet<u32> = e
            .nodes()
            .filter(|(_, n)| n.virtual_list)
            .map(|(_, n)| n.children[0])
            .collect();
        let virtual_parents: HashSet<u32> = e
            .nodes()
            .filter(|(_, n)| n.virtual_list)
            .map(|(id, _)| id)
            .chain(virtual_documents.iter().copied())
            .collect();
        let rebound = self.rebind_views(e);
        let b = self.bridge.clone();
        let vm = VM.get().ok_or(Error::Tree("Android VM unavailable"))?;
        context("sync", 0);
        let mut env = vm.get_env()?;
        self.delete_views(&mut env, &b, e)?;
        self.check_capacity(e)?;
        for (id, n) in e.nodes() {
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
        self.sync_image_fit(&mut env, &b, e)?;
        self.sync_image_tint(&mut env, &b, e)?;
        self.sync_children(&mut env, &b, e, &virtual_parents)?;
        self.sync_paint_order(&mut env, &b, e, &virtual_parents)?;
        self.sync_root(&mut env, &b, e)?;
        self.sync_frames(&mut env, &b, frames)?;
        self.sync_virtual_lists(&mut env, &b, e)?;
        self.sync_navigation(&mut env, &b, e)?;
        self.sync_back_interception(&mut env, &b, e)?;
        self.sync_modals(&mut env, &b, e)?;
        self.sync_native_controls(&mut env, e)?;
        self.root = e.root();
        self.applied = e.presentation_nodes();
        Ok(())
    }
}
