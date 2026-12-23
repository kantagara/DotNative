//! Phase 3: capacity guard and creation of the `NodeView` of every new node.
use crate::engine::{NodeTree, Scene};
use crate::platform::android::{
    log, native_kind, Bridge, Registry, LOG_ERROR, M, MAX_ANDROID_VIEWS,
};
use crate::{Error, Kind, Node, PresentDelta, Result};
use jni::{objects::JValue, JNIEnv};
use std::collections::{hash_map::Entry, HashSet};

impl Registry {
    pub(super) fn check_capacity(&self, e: &Scene, delta: &PresentDelta) -> Result<()> {
        // Hard guard for anything the pre-commit estimate missed: never create the
        // GlobalRef that would push the process towards ART's table overflow abort.
        // Only created nodes can lack a view (views of unchanged nodes survive).
        let creating = if delta.full {
            e.nodes()
                .filter(|(id, _)| !self.views.contains_key(id))
                .count()
        } else {
            delta
                .created
                .iter()
                .filter(|id| !self.views.contains_key(id))
                .count()
        };
        if self.views.len() + self.parked.len() + creating > MAX_ANDROID_VIEWS {
            log(
                LOG_ERROR,
                &format!(
                    "refusing to create {creating} native views ({} live or parked): Android limit is {MAX_ANDROID_VIEWS}",
                    self.views.len() + self.parked.len()
                ),
            );
            return Err(Error::Tree(
                "Android native view limit (40000) exceeded; virtualize long lists",
            ));
        }
        Ok(())
    }
    /// Whether the platform view of `n` must be mounted (again) this batch.
    pub(super) fn needs_mount(&self, id: u32, n: &Node, rebound: &HashSet<u32>) -> bool {
        n.kind == Kind::PlatformView
            && (self.mounted.get(&id).map(String::as_str) != Some(n.platform_view.as_ref())
                || rebound.contains(&id))
    }
    pub(super) fn create_view(
        &mut self,
        env: &mut JNIEnv,
        b: &Bridge,
        id: u32,
        n: &Node,
    ) -> Result<()> {
        if let Entry::Vacant(slot) = self.views.entry(id) {
            let v = b
                .host(
                    env,
                    M::Create,
                    id,
                    &[
                        JValue::Int(id as i32),
                        JValue::Int(native_kind(n.kind)),
                        JValue::Bool(n.virtual_list as u8),
                    ],
                )?
                .l()?;
            // Owner::Target method IDs are resolved against NodeView and called
            // unchecked: refuse anything else (create is final, this is the guard).
            if !env.is_instance_of(&v, b.node_view_class())? {
                return Err(Error::Tree("NativeHost.create must return a NodeView"));
            }
            slot.insert(env.new_global_ref(v)?);
        }
        Ok(())
    }
    pub(super) fn mount_view(&self, env: &mut JNIEnv, b: &Bridge, id: u32, n: &Node) -> Result<()> {
        let name = env.new_string(&*n.platform_view)?;
        b.call(
            env,
            self.views[&id].as_obj(),
            M::MountPlatformView,
            id,
            &[JValue::Int(id as i32), JValue::Object(&name)],
        )?;
        Ok(())
    }
}
