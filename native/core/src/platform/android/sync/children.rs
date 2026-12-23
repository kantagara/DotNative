//! Phase 5: attach and order children.
use crate::engine::{NodeTree, Scene};
use crate::platform::android::{Bridge, Registry, M};
use crate::Result;
use jni::{
    objects::{JObject, JValue},
    JNIEnv,
};

impl Registry {
    pub(super) fn sync_children(
        &self,
        env: &mut JNIEnv,
        b: &Bridge,
        e: &Scene,
        ids: &[u32],
    ) -> Result<()> {
        for &id in ids {
            let Some(node) = e.node(id) else { continue };
            if !node.kind.is_container() || super::is_virtual_parent(e, id, node) {
                continue;
            }
            if self
                .applied
                .get(&id)
                .is_none_or(|old| !std::ptr::eq(&**old, node) && (old.children != node.children))
            {
                env.with_local_frame(8, |env| -> Result<()> {
                    let children = env.new_object_array(
                        node.children.len() as i32,
                        b.view_class(),
                        JObject::null(),
                    )?;
                    for (index, child) in node.children.iter().enumerate() {
                        env.set_object_array_element(
                            &children,
                            index as i32,
                            self.views[child].as_obj(),
                        )?;
                    }
                    b.host(
                        env,
                        M::Children,
                        id,
                        &[
                            JValue::Object(self.views[&id].as_obj()),
                            JValue::Object(&children),
                        ],
                    )?;
                    Ok(())
                })?;
            }
        }
        Ok(())
    }
    pub(super) fn sync_paint_order(
        &self,
        env: &mut JNIEnv,
        b: &Bridge,
        e: &Scene,
        ids: &[u32],
    ) -> Result<()> {
        for &id in ids {
            let Some(node) = e.node(id) else { continue };
            if super::is_virtual_parent(e, id, node) {
                continue;
            }
            if self.applied.get(&id).is_none_or(|old| {
                !std::ptr::eq(&**old, node)
                    && ({
                        old.paint_children != node.paint_children || old.children != node.children
                    })
            }) {
                for child in &node.paint_children {
                    b.call(
                        env,
                        self.views[child].as_obj(),
                        M::BringToFront,
                        *child,
                        &[],
                    )?;
                }
            }
        }
        Ok(())
    }
}
