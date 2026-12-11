//! Sync phase 6: frames, visibility, enabled state, layer styling and hosted
//! platform views.
//! All calls below require the main thread, proven by `MainThreadMarker`.
//! INVARIANT (every `unwrap`/`expect` and `views[&id]` in this file): `create_view` builds each
//! view from `node.kind`, so downcasts to that kind's class cannot fail, every node of the
//! committed tree has a view after the create phase, and the engine already validated the
//! tree (virtual lists, scroll frames) before `present` runs.
use super::super::*;

impl NativeRegistry {
    pub(super) fn apply_frames(
        &mut self,
        engine: &Engine,
        frames: Vec<(u32, crate::engine::Frame)>,
    ) {
        for (id, frame) in frames {
            let node = engine.node(id).expect("frame preflight");
            let geometry_changed = self.frames.get(&id) != Some(&frame);
            if geometry_changed && node.kind != Kind::NavigationPage && node.kind != Kind::ModalHost
            {
                self.views[&id]
                    .layer()
                    .setTransform(objc2_quartz_core::CATransform3D::new_scale(1., 1., 1.));
                self.views[&id].setFrame(CGRect::new(
                    CGPoint::new(frame.x as CGFloat, frame.y as CGFloat),
                    CGSize::new(frame.width as CGFloat, frame.height as CGFloat),
                ));
            }
            if node.kind == Kind::PlatformView {
                self.mount_platform_view(id, node);
            }
            if geometry_changed {
                self.frames.insert(id, frame);
            }
            if !crate::platform::apple::box_layers::layer_needs_sync(
                self.applied.get(&id).map(|old| &**old),
                node,
                geometry_changed,
            ) {
                continue;
            }
            self.views[&id].setHidden(node.behavior.visibility != 0);
            if node.kind == Kind::BottomNavigationBar {
                self.views[&id].setUserInteractionEnabled(node.enabled);
            }
            if let Some(editor) = self.views[&id].downcast_ref::<text_input::NativeTextView>() {
                editor.setEditable(node.enabled);
                if !node.enabled {
                    editor.resignFirstResponder();
                }
            }
            if let Some(control) = self.views[&id].downcast_ref::<objc2_ui_kit::UIControl>() {
                control.setEnabled(node.enabled);
            }

            apply_visual(&self.views[&id].layer(), node);
            apply_gradient(&self.views[&id].layer(), node);
            crate::platform::apple::background::sync(
                &self.views[&id].layer(),
                node,
                self.backgrounds.entry(id).or_default(),
                self.applied.get(&id).is_none_or(|old| {
                    !std::ptr::eq(&**old, node) && (old.background_image != node.background_image)
                }),
            );
            crate::platform::apple::box_layers::apply(&self.views[&id].layer(), node);
            if node.kind == Kind::Image {
                let image = self.views[&id].downcast_ref::<UIImageView>().unwrap();
                // SAFETY: `value` is the live UIImage held by the image view and `size` is a plain
                //         getter.
                let fits = image.image().is_some_and(|value| unsafe {
                    let size = value.size();
                    let bounds = image.bounds().size;
                    size.width <= bounds.width && size.height <= bounds.height
                });
                image.setContentMode(match node.image_fit {
                    1 => UIViewContentMode::ScaleAspectFill,
                    2 => UIViewContentMode::ScaleToFill,
                    3 => UIViewContentMode::Center,
                    4 if fits => UIViewContentMode::Center,
                    _ => UIViewContentMode::ScaleAspectFit,
                });
            }
        }
    }
    fn mount_platform_view(&mut self, id: u32, node: &Node) {
        if self
            .hosted
            .get(&id)
            .is_some_and(|(name, _)| name == node.platform_view.as_ref())
        {
            let bounds = self.views[&id].bounds();
            if let Some((_, child)) = self.hosted.get(&id) {
                child.setFrame(bounds);
            }
            return;
        }
        if let Some((name, child)) = self.hosted.remove(&id) {
            crate::platform_view::detach(id, &name, Retained::as_ptr(&child).cast());
            child.removeFromSuperview();
        }
        let Some(pointer) = crate::platform_view::create(id, node.platform_view.as_ref()) else {
            return;
        };
        // SAFETY: plugin contract: create returns a +1 retained UIView (dotnative_core.h); the NonNull proves it is non-null.
        let Some(child) = (unsafe { Retained::<UIView>::from_raw(pointer.as_ptr().cast()) }) else {
            return;
        };
        child.setAutoresizingMask(
            UIViewAutoresizing::FlexibleWidth | UIViewAutoresizing::FlexibleHeight,
        );
        child.setFrame(self.views[&id].bounds());
        self.views[&id].addSubview(&child);
        self.hosted
            .insert(id, (node.platform_view.to_string(), child));
    }
}
