//! Phase 2: views of nodes the new model no longer has.
use crate::platform::android::{Bridge, Registry, M};
use crate::{Engine, Kind, Result};
use jni::{objects::JValue, JNIEnv};

impl Registry {
    pub(super) fn delete_views(&mut self, env: &mut JNIEnv, b: &Bridge, e: &Engine) -> Result<()> {
        let deleted: Vec<_> = self
            .views
            .keys()
            .filter(|id| e.node(**id).is_none())
            .copied()
            .collect();
        for id in deleted {
            self.frames.remove(&id);
            self.mounted.remove(&id);
            let v = self.views.remove(&id).unwrap();
            // `v` is dropped at the end of this iteration (DeleteGlobalRef), even if
            // Java throws: deleted nodes never keep their reference until stop.
            b.call(env, v.as_obj(), M::DetachPlatformView, id, &[])?;
            if matches!(
                self.applied.get(&id).map(|n| n.kind),
                Some(Kind::WebView | Kind::DatePicker | Kind::Picker)
            ) {
                b.host(env, M::ReleaseNode, id, &[JValue::Object(v.as_obj())])?;
            }
            b.host(env, M::Remove, id, &[JValue::Object(v.as_obj())])?;
        }
        Ok(())
    }
}
