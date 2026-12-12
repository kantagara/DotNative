use super::*;

// `self.entries[&id]` and `get_mut(&id).unwrap()` use live node ids, each of which has an entry
// after `create_entry`; the `FlippedView` downcast holds because `Entry::new` always builds a `FlippedView`.
impl Registry {
    /// Enabled state, visibility and alpha of the views whose node changed.
    pub(super) fn sync_enabled_and_visibility(
        &self,
        engine: &Engine,
        ids: &[u32],
        moved: &HashSet<u32>,
    ) {
        for id in ids {
            let (id, Some(node)) = (*id, engine.node(*id)) else {
                continue;
            };
            if !crate::platform::apple::box_layers::layer_needs_sync(
                self.applied.get(&id).map(|old| &**old),
                node,
                moved.contains(&id),
            ) {
                continue;
            }
            let entry = &self.entries[&id];
            if let Some(button) = &entry.button {
                button.setEnabled(node.enabled);
            }
            if let Some(extra) = &entry.extra {
                if let Some(control) = extra.downcast_ref::<objc2_app_kit::NSControl>() {
                    control.setEnabled(node.enabled);
                }
            }
            if let Some(text) = &entry.text_view {
                text.set_enabled(node.enabled);
            }
            // Navigation owns page visibility, including both pages while
            // animating. Reapplying hidden during a style update can cancel
            // AppKit's backing-layer animation on older macOS releases.
            if node.kind != Kind::NavigationPage {
                self.entries[&id]
                    .view
                    .setHidden(node.behavior.visibility != 0);
                // Keep AppKit's alpha in sync as well as the backing layer;
                // newly mounted views initialize their layer from this value.
                self.entries[&id]
                    .view
                    .setAlphaValue(node.visual.opacity as f64);
            }
        }
    }

    /// Layer transforms, gradients, background images and box styling.
    pub(super) fn sync_layers(&mut self, engine: &Engine, ids: &[u32], moved: &HashSet<u32>) {
        // Complete AppKit view updates before applying layer transforms.
        // A parent's visibility/alpha update can reset its descendants' layers.
        for id in ids {
            let (id, Some(node)) = (*id, engine.node(*id)) else {
                continue;
            };
            if !crate::platform::apple::box_layers::layer_needs_sync(
                self.applied.get(&id).map(|old| &**old),
                node,
                moved.contains(&id),
            ) {
                continue;
            }
            if let Some(layer) = self.entries[&id].view.layer() {
                if node.kind != Kind::NavigationPage {
                    let transform = apply_visual(&layer, node);
                    self.entries[&id]
                        .view
                        .downcast_ref::<FlippedView>()
                        .unwrap()
                        .set_visual_transform(transform);
                }
                apply_gradient(&layer, node);
                crate::platform::apple::background::sync(
                    &layer,
                    node,
                    &mut self.entries.get_mut(&id).unwrap().background,
                    self.applied.get(&id).is_none_or(|old| {
                        !std::ptr::eq(&**old, node)
                            && (old.background_image != node.background_image)
                    }),
                );
                crate::platform::apple::box_layers::apply(&layer, node);
            }
        }
    }

    /// Installs, updates and removes gesture recognisers.
    pub(super) fn sync_gestures(&self, engine: &Engine, ids: &[u32]) {
        for id in ids {
            let (id, Some(node)) = (*id, engine.node(*id)) else {
                continue;
            };
            gestures::sync(
                id,
                &self.entries[&id].view,
                self.applied.get(&id).map(|old| &**old),
                node,
                self.mtm,
            );
        }
    }
}
