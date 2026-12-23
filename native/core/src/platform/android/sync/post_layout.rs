//! Phase 7: lists, navigation and modals, which need children and frames in place.
use crate::engine::{NodeTree, Scene};
use crate::platform::android::{Bridge, Registry, M};
use crate::{Error, Kind, PresentDelta, Result};
use jni::{
    objects::{JObject, JValue},
    JNIEnv,
};
use std::collections::HashSet;

impl Registry {
    /// Virtual lists whose rows, row offsets or list state may have changed.
    /// A list is the node itself, its document (parent of the rows) or one of
    /// its rows, so each touched node nominates itself, its parent and its
    /// grandparent when they are virtual lists. Rows enter through `created`,
    /// leave through their document (`changed`), and shift through `moved`.
    pub(super) fn lists_to_sync(e: &Scene, delta: &PresentDelta) -> Vec<u32> {
        if delta.full {
            return e
                .nodes()
                .filter(|(_, n)| n.virtual_list)
                .map(|(id, _)| id)
                .collect();
        }
        let mut lists = HashSet::new();
        for id in delta.touched() {
            let parent = e.parent(id);
            let grandparent = parent.and_then(|p| e.parent(p));
            for candidate in [Some(id), parent, grandparent].into_iter().flatten() {
                if e.node(candidate).is_some_and(|n| n.virtual_list) {
                    lists.insert(candidate);
                }
            }
        }
        lists.into_iter().collect()
    }
    /// Navigation hosts to present: the host itself or one of its pages was
    /// created, changed or moved. `NativeHost.navigation` also resets the
    /// visibility of every page, so a page change must revisit its host.
    pub(super) fn navigations_to_sync(e: &Scene, delta: &PresentDelta) -> Vec<u32> {
        if delta.full {
            return e
                .nodes()
                .filter(|(_, n)| n.kind == Kind::Navigation)
                .map(|(id, _)| id)
                .collect();
        }
        let mut hosts = HashSet::new();
        for id in delta.touched() {
            for candidate in [Some(id), e.parent(id)].into_iter().flatten() {
                if e.node(candidate)
                    .is_some_and(|n| n.kind == Kind::Navigation)
                {
                    hosts.insert(candidate);
                }
            }
        }
        hosts.into_iter().collect()
    }
    pub(super) fn sync_virtual_lists(
        &self,
        env: &mut JNIEnv,
        b: &Bridge,
        e: &Scene,
        lists: &[u32],
    ) -> Result<()> {
        for &id in lists {
            let Some(node) = e.node(id) else { continue };
            let document = e
                .node(node.children[0])
                .ok_or(Error::Tree("virtual list document is missing"))?;
            env.with_local_frame(8, |env| -> Result<()> {
                let rows = env.new_object_array(
                    document.children.len() as i32,
                    b.view_class(),
                    JObject::null(),
                )?;
                let mut positions = Vec::with_capacity(document.children.len() + 1);
                for (index, child) in document.children.iter().enumerate() {
                    env.set_object_array_element(&rows, index as i32, self.views[child].as_obj())?;
                    positions.push(e.frame(*child)?.y);
                }
                positions.push(e.frame(node.children[0])?.height);
                let offsets = env.new_float_array(positions.len() as i32)?;
                env.set_float_array_region(&offsets, 0, &positions)?;
                b.host(
                    env,
                    M::VirtualList,
                    id,
                    &[
                        JValue::Object(self.views[&id].as_obj()),
                        JValue::Object(&rows),
                        JValue::Object(&offsets),
                    ],
                )?;
                Ok(())
            })?;
        }
        Ok(())
    }
    pub(super) fn sync_navigation(
        &self,
        env: &mut JNIEnv,
        b: &Bridge,
        e: &Scene,
        hosts: &[u32],
    ) -> Result<()> {
        for &id in hosts {
            let Some(node) = e.node(id) else { continue };
            env.with_local_frame(8, |env| -> Result<()> {
                let pages = env.new_object_array(
                    node.children.len() as i32,
                    b.view_class(),
                    JObject::null(),
                )?;
                for (index, child) in node.children.iter().enumerate() {
                    env.set_object_array_element(&pages, index as i32, self.views[child].as_obj())?;
                }
                b.host(
                    env,
                    M::Navigation,
                    id,
                    &[
                        JValue::Object(self.views[&id].as_obj()),
                        JValue::Object(&pages),
                        JValue::Int(node.control.value as i32),
                        JValue::Int(node.navigation_transition as i32),
                        JValue::Float(node.navigation_duration),
                        JValue::Int(node.navigation_easing as i32),
                    ],
                )?;
                Ok(())
            })?;
        }
        Ok(())
    }
    pub(super) fn sync_back_interception(
        &self,
        env: &mut JNIEnv,
        b: &Bridge,
        e: &Scene,
        hosts: &[u32],
    ) -> Result<()> {
        for &id in hosts {
            let Some(node) = e.node(id) else { continue };
            if self.applied.get(&id).is_none_or(|old| {
                !std::ptr::eq(&**old, node) && (old.back_intercept != node.back_intercept)
            }) {
                b.host(
                    env,
                    M::BackInterception,
                    id,
                    &[
                        JValue::Object(self.views[&id].as_obj()),
                        JValue::Bool(node.back_intercept as u8),
                    ],
                )?;
            }
        }
        Ok(())
    }
    /// After children and frames: the host is presented in NativeHost's overlay.
    pub(super) fn sync_modals(
        &self,
        env: &mut JNIEnv,
        b: &Bridge,
        e: &Scene,
        ids: &[u32],
    ) -> Result<()> {
        for &id in ids {
            let Some(node) = e.node(id) else { continue };
            if node.kind != Kind::ModalHost {
                continue;
            }
            if self
                .applied
                .get(&id)
                .is_some_and(|old| old.kind == Kind::ModalHost && old.modal == node.modal)
            {
                continue;
            }
            env.with_local_frame(8, |env| -> Result<()> {
                let count = node.modal.detents.len() as i32;
                let heights = env.new_float_array(count)?;
                let kinds = env.new_int_array(count)?;
                let values: Vec<f32> = node.modal.detents.iter().map(|d| d.1).collect();
                let codes: Vec<i32> = node.modal.detents.iter().map(|d| d.0 as i32).collect();
                env.set_float_array_region(&heights, 0, &values)?;
                env.set_int_array_region(&kinds, 0, &codes)?;
                b.host(
                    env,
                    M::Modal,
                    id,
                    &[
                        JValue::Object(self.views[&id].as_obj()),
                        JValue::Int(node.modal.style as i32),
                        JValue::Int(node.modal.flags as i32),
                        JValue::Object(&heights),
                        JValue::Object(&kinds),
                        JValue::Int(node.modal.selected as i32),
                    ],
                )?;
                Ok(())
            })?;
        }
        Ok(())
    }
}
