//! Phase 1: views of recycled rows move to their new ids.
use crate::platform::android::{controls, Registry};
use crate::Engine;
use std::collections::HashSet;

impl Registry {
    /// Rebinds views, mounted names and event bindings for recycled rows and
    /// returns the new ids of rebound platform views.
    pub(super) fn rebind_views(&mut self, e: &Engine) -> HashSet<u32> {
        let mut rebound = HashSet::new();
        for (old, new) in crate::platform::row_recycling::plan(&self.applied, e) {
            if let Some(view) = self.views.remove(&old) {
                self.views.insert(new, view);
                if let Some(name) = self.mounted.remove(&old) {
                    self.mounted.insert(new, name);
                    rebound.insert(new);
                }
                crate::events::rebind(old, new);
                controls::rebind(old, new);
            }
        }
        crate::events::retain_bindings(|id| e.node(id).is_some());
        rebound
    }
}
