//! Phase 7: lists, navigation and modals, which need children and frames in place.
use crate::platform::android::{Bridge, Registry, M};
use crate::{Engine, Error, Kind, Result};
use jni::{
    objects::{JObject, JValue},
    JNIEnv,
};

impl Registry {
    pub(super) fn sync_virtual_lists(
        &self,
        env: &mut JNIEnv,
        b: &Bridge,
        e: &Engine,
    ) -> Result<()> {
        for (id, node) in e.nodes().filter(|(_, n)| n.virtual_list) {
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
    pub(super) fn sync_navigation(&self, env: &mut JNIEnv, b: &Bridge, e: &Engine) -> Result<()> {
        for (id, node) in e.nodes().filter(|(_, n)| n.kind == Kind::Navigation) {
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
        e: &Engine,
    ) -> Result<()> {
        for (id, node) in e.nodes().filter(|(_, n)| n.kind == Kind::Navigation) {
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
    pub(super) fn sync_modals(&self, env: &mut JNIEnv, b: &Bridge, e: &Engine) -> Result<()> {
        for (id, node) in e.nodes().filter(|(_, n)| n.kind == Kind::ModalHost) {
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
