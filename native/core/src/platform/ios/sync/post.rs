//! Sync phase 8, after layer animations are re-enabled: navigation stacks,
//! modals, the window background and the mounted root.
//! All calls below require the main thread, proven by `MainThreadMarker`.
use super::super::*;

impl NativeRegistry {
    pub(super) fn post_layout(&mut self, engine: &Engine) {
        for (id, node) in engine.nodes() {
            if node.kind == Kind::Navigation {
                let view = self.views[&id]
                    .downcast_ref::<navigation::NavigationView>()
                    .unwrap();
                view.sync(engine, &self.views, node);
            }
        }
        modal::sync(&mut self.modals, engine, &self.views, &self.host, self.mtm);
        if engine.node(engine.root()).is_some() {
            let background = color(engine.window_background());
            self.host.setBackgroundColor(Some(&background));
            if let Some(parent) = self.host.superview() {
                parent.setBackgroundColor(Some(&background));
            }
            if let Some(window) = self.host.window() {
                window.setBackgroundColor(Some(&background));
                if let Some(navigation) = engine.window_navigation() {
                    let mode = navigation.control.focus_revision as isize;
                    unsafe {
                        let current: isize = msg_send![&window, overrideUserInterfaceStyle];
                        if current != mode {
                            let _: () = msg_send![&window, setOverrideUserInterfaceStyle: mode];
                        }
                    }
                }
            }
        }
        if engine.root() != 0 && self.mounted_root != engine.root() {
            self.host.addSubview(&self.views[&engine.root()]);
        }
        self.mounted_root = engine.root();
        self.applied = engine.presentation_nodes();
    }
}
