//! Sync phase 8, after layer animations are re-enabled: navigation stacks,
//! modals, the window background and the mounted root.
//! All calls below require the main thread, proven by `MainThreadMarker`.
//! INVARIANT (every `unwrap`/`expect` and `views[&id]` in this file): `create_view` builds each
//! view from `node.kind`, so downcasts to that kind's class cannot fail, every node of the
//! committed tree has a view after the create phase, and the engine already validated the
//! tree (virtual lists, scroll frames) before `present` runs.
use super::super::*;

impl NativeRegistry {
    pub(super) fn post_layout(
        &mut self,
        engine: &Engine,
        delta: &crate::PresentDelta,
        visit: &delta::Visit,
        navigations: &HashSet<u32>,
    ) {
        // `navigations` also holds those still in flight from their last sync (a
        // transition or stack change), which are revisited although unchanged.
        if delta.full {
            self.nav_busy.clear();
        }
        for id in navigations.iter().copied() {
            let Some(node) = engine.node(id).filter(|n| n.kind == Kind::Navigation) else {
                self.nav_busy.remove(&id);
                continue;
            };
            let view = self.views[&id]
                .downcast_ref::<navigation::NavigationView>()
                .unwrap();
            if view.sync(engine, &self.views, node) {
                self.nav_busy.insert(id);
            } else {
                self.nav_busy.remove(&id);
            }
        }
        let hosts: Vec<u32> = if delta.full {
            engine
                .nodes()
                .filter(|(_, n)| n.kind == Kind::ModalHost)
                .map(|(id, _)| id)
                .collect()
        } else {
            visit
                .touched
                .iter()
                .copied()
                .filter(|id| engine.node(*id).is_some_and(|n| n.kind == Kind::ModalHost))
                .collect()
        };
        modal::sync(
            &mut self.modals,
            engine,
            &self.views,
            &self.host,
            self.mtm,
            &hosts,
        );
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
                    // SAFETY: `window` is the live key UIWindow and `overrideUserInterfaceStyle`
                    //         and its setter use UIUserInterfaceStyle, an NSInteger (`mode` is 0, 1
                    //         or 2, validated by the engine).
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
