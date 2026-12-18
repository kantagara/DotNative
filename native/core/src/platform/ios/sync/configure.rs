//! Sync phases 3 and 4: create the view of every new node, then apply the
//! changed node properties (style, text, images, control values) to its view.
//! All calls below require the main thread, proven by `MainThreadMarker`.
//! INVARIANT (every `unwrap`/`expect` and `views[&id]` in this file): `create_view` builds each
//! view from `node.kind`, so downcasts to that kind's class cannot fail, every node of the
//! committed tree has a view after the create phase, and the engine already validated the
//! tree (virtual lists, scroll frames) before `present` runs.
use super::super::*;

impl NativeRegistry {
    pub(super) fn create_and_configure(
        &mut self,
        engine: &Engine,
        visit: &delta::Visit,
        content: &[u32],
    ) {
        // Every scroll view and collection that `configure_contents` will
        // reconfigure stops reporting until it has; views created below start
        // in that state.
        for id in content {
            let Some(view) = self.views.get(id) else {
                continue;
            };
            if let Some(collection) = view.downcast_ref::<collection::NativeCollection>() {
                collection.begin_update();
            }
            if let Some(scroll) = view.downcast_ref::<scroll::NativeScroll>() {
                scroll.begin_update();
            }
        }
        for id in visit.configure.iter().copied() {
            let node = engine.node(id).expect("configure ids are live");
            let view = self
                .views
                .entry(id)
                .or_insert_with(|| create_view(id, node, self.mtm));
            if node.kind == Kind::BottomNavigationBar
                && self.applied.get(&id).is_none_or(|old| {
                    !std::ptr::eq(&**old, node) && (old.bottom_navigation != node.bottom_navigation)
                })
            {
                view.downcast_ref::<bottom_navigation::NativeTabBar>()
                    .unwrap()
                    .configure(node);
            }
            if self.applied.get(&id).is_none_or(|old| {
                !std::ptr::eq(&**old, node) && (old.resolved_flow != node.resolved_flow)
            }) {
                // semanticContentAttribute is not inherited; natural text
                // alignment, sliders and switches read it from each view.
                let semantic: isize = if node.is_rtl() { 4 } else { 3 };
                // SAFETY: `view` is a live UIView and `setSemanticContentAttribute:` takes one
                //         NSInteger enum value (3 or 4); the subviews iterated are live UIViews.
                unsafe {
                    let _: () = msg_send![&**view, setSemanticContentAttribute: semantic];
                    // Leaf wrappers own their control subviews; container
                    // subviews are other nodes with their own direction.
                    if !node.kind.is_container() {
                        for child in view.subviews().iter() {
                            let _: () = msg_send![&*child, setSemanticContentAttribute: semantic];
                        }
                    }
                }
            }
            if self.applied.get(&id).is_none_or(|old| {
                !std::ptr::eq(&**old, node)
                    && ({
                        old.text != node.text
                            || old.style != node.style
                            || old.font_revision != node.font_revision
                            || old.font_asset != node.font_asset
                            || old.font_axes != node.font_axes
                            || old.typography != node.typography
                            || old.text_runs != node.text_runs
                            || old.resolved_flow != node.resolved_flow
                            || old.extended_layout != node.extended_layout
                            || old.padding() != node.padding()
                            || old.control != node.control
                            || old.text_input != node.text_input
                            || old.image != node.image
                            || old.image_tint != node.image_tint
                    })
            }) {
                apply_style(view, node.style);
                if node.kind == Kind::NavigationPage {
                    // UIKit owns chrome that can extend outside the page's bounds.
                    view.layer().setMasksToBounds(false);
                }
                configure_kind(view, self.applied.get(&id).map(|old| &**old), node);
            }
            if matches!(node.kind, Kind::Picker | Kind::DatePicker | Kind::WebView) {
                controls::sync(id, view, self.applied.get(&id).map(|old| &**old), node);
            }
        }
    }
}

/// Applies the per-kind properties of `node` to its view. `old` is the node
/// last presented for this id, if any.
fn configure_kind(view: &UIView, old: Option<&Node>, node: &Node) {
    match node.kind {
        Kind::VStack
        | Kind::ScrollView
        | Kind::Navigation
        | Kind::NavigationPage
        | Kind::NavigationHeader
        | Kind::ModalHost
        | Kind::PlatformView => (),
        Kind::BottomNavigationBar | Kind::DesktopNavigation => (),
        Kind::Picker | Kind::DatePicker | Kind::WebView => (),
        Kind::TextField => {
            if let Some(field) = view.downcast_ref::<text_input::NativeTextView>() {
                field.configure(node);
            } else {
                let field = view.downcast_ref::<NativeTextField>().unwrap();
                field.ivars().padding.set(node.padding().map(CGFloat::from));
                configure_field(field, node, Some(field.ivars().id));
            }
            if old
                .is_some_and(|old| !std::ptr::eq(old, node) && (old.text_input != node.text_input))
                && view.isFirstResponder()
            {
                view.reloadInputViews();
            }
        }
        Kind::RadioButton => configure_radio(
            view.downcast_ref::<NativeRadio>().unwrap(),
            node,
            node.padding().map(CGFloat::from),
        ),
        Kind::Switch => {
            let control = view.downcast_ref::<UISwitch>().unwrap();
            control.setOn(node.control.value != 0.);
        }
        Kind::Slider => {
            let control = view.downcast_ref::<UISlider>().unwrap();
            control.setMinimumValue(node.control.minimum);
            control.setMaximumValue(node.control.maximum);
            control.setValue(node.control.value);
        }
        Kind::Image | Kind::Icon => {
            let image = view.downcast_ref::<UIImageView>().unwrap();
            // Fixed-size nodes may skip measurement; render an undecodable
            // payload empty rather than aborting the presentation.
            image.setImage(decoded_image(node).ok().as_deref());
            image.setContentMode(UIViewContentMode::ScaleAspectFit);
            // SAFETY: `image` is the live UIImageView and the colour a live UIColor that lives for
            //         the call; `setTintColor:` takes one UIColor.
            unsafe {
                image.setTintColor(Some(&color(
                    node.image_tint.unwrap_or(node.style.foreground),
                )));
            }
        }
        Kind::Text => {
            let label = view
                .downcast_ref::<PaddedLabel>()
                .expect("registry kind invariant");
            label.ivars().padding.set(node.padding().map(CGFloat::from));
            configure_label(label, node);
            label.setNeedsDisplay();
        }
        Kind::Button => configure_button(
            view.downcast_ref::<UIButton>()
                .expect("registry kind invariant"),
            node,
            node.padding().map(CGFloat::from),
        ),
    }
}
