//! Phase 6: window chrome, root view and frames.
use crate::platform::android::{color, Bridge, Registry, M};
use crate::{
    engine::{Frame, NodeTree, Scene},
    Result,
};
use jni::{
    objects::{JObject, JValue},
    JNIEnv,
};

impl Registry {
    pub(super) fn sync_root(&mut self, env: &mut JNIEnv, b: &Bridge, e: &Scene) -> Result<()> {
        if e.node(e.root()).is_some() {
            let background = e.window_background();
            if self.root != e.root() || self.window_background != background {
                // Transparent content leaves the runner's initial OS surface intact.
                // NavigationHost provides the effective application's opaque palette.
                if background[3] == 255 {
                    b.host(env, M::Chrome, e.root(), &[JValue::Int(color(background))])?;
                }
                self.window_background = background;
            }
        }
        if self.root != e.root() {
            let null = JObject::null();
            let root = self
                .views
                .get(&e.root())
                .map(|v| v.as_obj())
                .unwrap_or(&null);
            b.host(env, M::Root, e.root(), &[JValue::Object(root)])?;
        }
        Ok(())
    }
    pub(super) fn sync_frames(
        &mut self,
        env: &mut JNIEnv,
        b: &Bridge,
        frames: Vec<(u32, Frame)>,
    ) -> Result<()> {
        for (id, f) in frames {
            if self.frames.get(&id) == Some(&f) {
                continue;
            }
            b.host(
                env,
                M::Frame,
                id,
                &[
                    JValue::Object(self.views[&id].as_obj()),
                    JValue::Float(f.x),
                    JValue::Float(f.y),
                    JValue::Float(f.width),
                    JValue::Float(f.height),
                ],
            )?;
            self.frames.insert(id, f);
        }
        Ok(())
    }
}
