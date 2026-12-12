//! Phase 2: parks, evicts and deletes views of nodes the new model no longer has.
use crate::platform::android::{controls, Bridge, Parked, Registry, M};
use crate::platform::row_recycling::Recycling;
use crate::{Engine, Kind, PresentDelta, Result};
use jni::{objects::JValue, JNIEnv};

impl Registry {
    pub(super) fn delete_views(
        &mut self,
        env: &mut JNIEnv,
        b: &Bridge,
        e: &Engine,
        delta: &PresentDelta,
        recycling: &Recycling,
    ) -> Result<()> {
        self.park_views(env, b, delta, recycling)?;
        self.evict_views(env, b, delta, recycling)?;
        let deleted: Vec<_> = if delta.full {
            self.frames.retain(|id, _| e.node(*id).is_some());
            self.views
                .keys()
                .filter(|id| e.node(**id).is_none())
                .copied()
                .collect()
        } else {
            // Ids whose view was rebound to a new row are no longer in `views`
            // but may still have cached frames; parked ones moved out as well.
            for id in &delta.removed {
                self.frames.remove(id);
                self.mounted.remove(id);
            }
            delta
                .removed
                .iter()
                .filter(|id| self.views.contains_key(id))
                .copied()
                .collect()
        };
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
    /// Moves the views of removed nodes the pool holds out of the live maps and
    /// detaches the root of every parked tree from its parent (the descendants
    /// stay attached inside it), so a parked row is out of the view hierarchy,
    /// hit testing and accessibility. Only the view and its mounted platform
    /// view name move, exactly what `rebind_views` moves. Node state (frames,
    /// `applied`) is dropped as for any removed node.
    fn park_views(
        &mut self,
        env: &mut JNIEnv,
        b: &Bridge,
        delta: &PresentDelta,
        recycling: &Recycling,
    ) -> Result<()> {
        // A full present parks nothing: its removed views are deleted below.
        if delta.full {
            return Ok(());
        }
        for &id in &delta.removed {
            if !self.pool.holds(id) {
                continue;
            }
            self.frames.remove(&id);
            let mounted = self.mounted.remove(&id);
            let Some(view) = self.views.remove(&id) else {
                continue;
            };
            // A row that leaves mid-gesture must end it under its own id: the
            // reset would otherwise run when the view is revived and report the
            // cancellation for the new item. Java drops the recognizer and its
            // long-press timer.
            if self.applied.get(&id).is_some_and(|n| n.gestures.mask != 0) {
                b.host(
                    env,
                    M::Gestures,
                    id,
                    &[
                        JValue::Object(view.as_obj()),
                        JValue::Int(0),
                        JValue::Int(0),
                        JValue::Float(0.),
                        JValue::Int(0),
                        JValue::Int(0),
                        JValue::Int(0),
                    ],
                )?;
            }
            self.parked.insert(id, Parked { view, mounted });
        }
        for root in &recycling.parked_roots {
            if let Some(parked) = self.parked.get(root) {
                b.host(
                    env,
                    M::Remove,
                    *root,
                    &[JValue::Object(parked.view.as_obj())],
                )?;
            }
        }
        Ok(())
    }
    /// Destroys parked views the pool let go of (overflow, list removed, full
    /// present) exactly as deleting a removed node does. Parked rows only hold
    /// plain containers, text, buttons and images, so nothing needs
    /// `ReleaseNode`.
    fn evict_views(
        &mut self,
        env: &mut JNIEnv,
        b: &Bridge,
        delta: &PresentDelta,
        recycling: &Recycling,
    ) -> Result<()> {
        let mut evicted = recycling.evicted.clone();
        if delta.full {
            // The pool evicts everything on a full present; whatever it did not
            // name must not outlive the registry's view of the tree either.
            evicted.extend(self.parked.keys().copied());
        }
        for id in evicted {
            let Some(parked) = self.parked.remove(&id) else {
                continue;
            };
            controls::forget(id);
            let v = parked.view;
            b.call(env, v.as_obj(), M::DetachPlatformView, id, &[])?;
            b.host(env, M::Remove, id, &[JValue::Object(v.as_obj())])?;
        }
        Ok(())
    }
}
