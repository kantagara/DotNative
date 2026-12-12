//! Applies a committed Navigation node to its UINavigationController.
//! All calls below require the main thread, proven by `MainThreadMarker`.
use super::{action::NativeAction, *};
use crate::platform::ios::color;

impl NavigationView {
    /// Returns true while a transition or stack change is still in flight, so
    /// the next present revisits this navigation even if its node is unchanged.
    pub(in crate::platform::ios) fn sync(
        &self,
        engine: &Engine,
        views: &HashMap<u32, Retained<UIView>>,
        node: &Node,
    ) -> bool {
        let background_changed = self.sync_chrome(node);
        self.sync_pages(engine, views, node, background_changed);
        self.sync_stack(node)
    }

    /// Interface style, semantic direction and bar background. Returns whether
    /// the background changed (page headers then need a new appearance).
    fn sync_chrome(&self, node: &Node) -> bool {
        let ivars = self.ivars();
        // SAFETY: `ivars.controller` is the live UINavigationController owned by this view;
        //         `overrideUserInterfaceStyle` and its setter use UIUserInterfaceStyle, an
        //         NSInteger (`mode` is 0, 1 or 2, validated by the engine).
        unsafe {
            let mode = node.control.focus_revision as isize;
            let current: isize = msg_send![&ivars.controller, overrideUserInterfaceStyle];
            if current != mode {
                let _: () = msg_send![&ivars.controller, setOverrideUserInterfaceStyle: mode];
            }
        }
        // Stock UIKit push/pop animations, the interactive pop gesture and the
        // bar layout mirror with the semantic attribute (3 forceLTR, 4 forceRTL).
        let semantic: isize = if node.is_rtl() { 4 } else { 3 };
        // SAFETY: `controller_view` is the live view of the owned UINavigationController;
        //         `semanticContentAttribute` and its setter use an NSInteger enum (3 or 4).
        unsafe {
            let controller_view = ivars.controller.view().unwrap();
            let current: isize = msg_send![&controller_view, semanticContentAttribute];
            if current != semantic {
                let _: () = msg_send![&controller_view, setSemanticContentAttribute: semantic];
                let bar = ivars.controller.navigationBar();
                let _: () = msg_send![&bar, setSemanticContentAttribute: semantic];
            }
        }
        let background_changed = ivars.background.get() != Some(node.style.background);
        if background_changed {
            let appearance = UINavigationBarAppearance::new(self.mtm());
            appearance.configureWithOpaqueBackground();
            appearance.setBackgroundColor(Some(&color(node.style.background)));
            let bar = ivars.controller.navigationBar();
            bar.setStandardAppearance(&appearance);
            bar.setScrollEdgeAppearance(Some(&appearance));
            bar.setCompactAppearance(Some(&appearance));
            bar.setCompactScrollEdgeAppearance(Some(&appearance));
            ivars
                .controller
                .view()
                .unwrap()
                .setBackgroundColor(Some(&color(node.style.background)));
            ivars.background.set(Some(node.style.background));
        }
        ivars.intercept.set(node.back_intercept);
        background_changed
    }

    /// Creates, updates and drops the page controllers and their headers.
    fn sync_pages(
        &self,
        engine: &Engine,
        views: &HashMap<u32, Retained<UIView>>,
        node: &Node,
        background_changed: bool,
    ) {
        let ivars = self.ivars();
        // INVARIANT: the engine validates every batch, so each child of a
        // Navigation node exists (`engine.node(*id).unwrap()` below) and is a page.
        let mut pages = ivars.pages.borrow_mut();
        for (position, id) in node.children.iter().enumerate() {
            // Only the top page above the root swaps its back button.
            let intercepted =
                node.back_intercept && position > 0 && position + 1 == node.control.value as usize;
            let page = pages.entry(*id).or_insert_with(|| {
                let controller = ScreenController::new(&views[id], self.mtm());
                // SAFETY: `controller` is the live ScreenController just created;
                //         `setEdgesForExtendedLayout:` takes one NSUInteger UIRectEdge mask.
                unsafe {
                    let _: () = msg_send![&controller, setEdgesForExtendedLayout: 0usize];
                }
                Retained::into_super(controller)
            });
            let model = engine.node(*id).unwrap();
            page.setTitle(Some(&NSString::from_str(&model.text)));
            // Preserve the registry-owned root and load it only when UIKit presents
            // the controller. Eager setView/configuration before navigation makes
            // iOS 26 compute a compact initial scroll inset for a large-title page.
            let screen = page.downcast_ref::<ScreenController>().unwrap();
            if node.children.last() == Some(id) {
                screen.ivars().transition.set(animator::Spec {
                    kind: node.navigation_transition,
                    duration: node.navigation_duration as f64,
                    easing: node.navigation_easing,
                    rtl: node.is_rtl(),
                });
            }
            let root_scroll = model
                .children
                .first()
                .and_then(|id| views.get(id))
                .and_then(|view| view.downcast_ref::<UIScrollView>());
            let scroll_changed = screen.ivars().scroll.borrow().as_deref() != root_scroll;
            let large_changed =
                screen.ivars().large.replace(model.header.large_title) != model.header.large_title;
            if scroll_changed {
                if let Some(old) = screen.ivars().scroll.borrow().as_ref() {
                    old.setScrollsToTop(false);
                }
                *screen.ivars().scroll.borrow_mut() = root_scroll.map(|scroll| scroll.retain());
            }
            if screen.isViewLoaded() && (scroll_changed || large_changed) {
                screen.configure_scroll();
            }
            page.downcast_ref::<ScreenController>()
                .unwrap()
                .ivars()
                .visible
                .set(model.header.visible);
            if background_changed
                || scroll_changed
                || ivars.headers.borrow().get(id) != Some(&(model.header.clone(), intercepted))
            {
                let extended =
                    root_scroll.is_some() || model.header.large_title || model.header.opacity < 1.;
                page.setExtendedLayoutIncludesOpaqueBars(extended);
                // SAFETY: `page` is a live UIViewController; `setEdgesForExtendedLayout:` takes one
                //         NSUInteger UIRectEdge mask (15 all edges, 14 all but the top).
                unsafe {
                    let _: () = msg_send![&**page, setEdgesForExtendedLayout: if extended { 15usize } else { 14usize }];
                }
                let item = page.navigationItem();
                let appearance = UINavigationBarAppearance::new(self.mtm());
                appearance.configureWithTransparentBackground();
                let mut background = node.style.background;
                background[3] = (background[3] as f32 * model.header.opacity).round() as u8;
                appearance.setBackgroundColor(Some(&color(background)));
                item.setStandardAppearance(Some(&appearance));
                // iOS 26 hosts large title content inside UIScrollView. An
                // opaque scroll-edge background can cover that native title
                // after a push; let the page surface show through at the edge.
                let scroll_edge = UINavigationBarAppearance::new(self.mtm());
                scroll_edge.configureWithTransparentBackground();
                item.setScrollEdgeAppearance(Some(if model.header.large_title {
                    &scroll_edge
                } else {
                    &appearance
                }));
                item.setCompactAppearance(Some(&appearance));
                item.setCompactScrollEdgeAppearance(Some(&appearance));
                item.setLargeTitleDisplayMode(if model.header.large_title {
                    UINavigationItemLargeTitleDisplayMode::Always
                } else {
                    UINavigationItemLargeTitleDisplayMode::Never
                });
                item.setHidesBackButton_animated(!model.header.back_visible || intercepted, false);
                item.setLeftItemsSupplementBackButton(true);
                let actions: Vec<_> = model
                    .header
                    .actions
                    .iter()
                    .enumerate()
                    .map(|(index, title)| NativeAction::new(*id, index, title, self.mtm()))
                    .collect();
                let mut leading = actions[..model.header.leading].to_vec();
                if intercepted && model.header.back_visible {
                    leading.insert(0, NativeAction::back(ivars.id, self.mtm()));
                }
                item.setLeftBarButtonItems(Some(&NSArray::from_retained_slice(&leading)));
                // UIKit lays right items from the trailing edge inward.
                let right: Vec<_> = actions[model.header.leading..]
                    .iter()
                    .rev()
                    .cloned()
                    .collect();
                item.setRightBarButtonItems(Some(&NSArray::from_retained_slice(&right)));
                ivars
                    .headers
                    .borrow_mut()
                    .insert(*id, (model.header.clone(), intercepted));
            }
        }
        pages.retain(|id, _| node.children.contains(id));
        ivars
            .headers
            .borrow_mut()
            .retain(|id, _| node.children.contains(id));
    }

    /// Applies the page stack to the controller with UIKit's push/pop operations.
    fn sync_stack(&self, node: &Node) -> bool {
        let ivars = self.ivars();
        if !ivars.transitioning.get() {
            if let Some(current) = ivars.controller.topViewController() {
                if let Some(screen) = current.downcast_ref::<ScreenController>() {
                    ivars
                        .controller
                        .setNavigationBarHidden_animated(!screen.ivars().visible.get(), false);
                    self.sync_gestures();
                }
            }
        }
        let target = node.children[..node.control.value as usize].to_vec();
        if *ivars.requested.borrow() == target || ivars.transitioning.get() {
            return ivars.transitioning.get();
        }
        // The `pages` borrow ends here: UIKit may call back into the delegate
        // synchronously from setViewControllers and the push/pop calls below.
        // INVARIANT: sync_pages inserted a controller for every child, and
        // `target` is a prefix of `node.children` (value is validated by the engine).
        let controllers: Vec<_> = {
            let pages = ivars.pages.borrow();
            target.iter().map(|id| pages[id].clone()).collect()
        };
        let desired = NSArray::from_retained_slice(&controllers);
        let current = ivars.controller.viewControllers();
        // UIKit disables its interactive driver when the delegate advertises a
        // custom animator, even when that method returns nil. Refresh the cached
        // optional methods only when switching between stock/custom transitions.
        let custom = node.navigation_transition != 0;
        if ivars.custom_animation.replace(custom) != custom {
            // SAFETY: `ivars.controller` is the live UINavigationController owned by this view; its
            //         delegate property is weak and `self` implements the delegate protocol.
            unsafe {
                ivars.controller.setDelegate(None);
                ivars
                    .controller
                    .setDelegate(Some(ProtocolObject::from_ref(self)));
            }
        }
        let animated = current.count() != 0 && node.navigation_transition != 3;
        *ivars.requested.borrow_mut() = target;
        if current.isEqualToArray(&desired) {
            return false;
        }
        let container = ivars.controller.view().expect("navigation controller view");
        container.setFrame(self.bounds());
        container.layoutIfNeeded();
        // Use UIKit's actual push/pop operations. Do not force layout after
        // starting a transition or wrap it in the renderer's disabled-actions transaction.
        if animated
            && desired.count() == current.count() + 1
            && (0..current.count()).all(|i| current.objectAtIndex(i) == desired.objectAtIndex(i))
        {
            ivars
                .controller
                .pushViewController_animated(&controllers[controllers.len() - 1], true);
        } else if animated
            && desired.count() < current.count()
            && (0..desired.count()).all(|i| desired.objectAtIndex(i) == current.objectAtIndex(i))
        {
            ivars
                .controller
                .popToViewController_animated(&controllers[controllers.len() - 1], true);
        } else {
            ivars
                .controller
                .setViewControllers_animated(&desired, false);
        }
        // The new top page's bar state settles with the stack; look again next present.
        true
    }
}
