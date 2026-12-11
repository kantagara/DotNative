//! UIKit owns transition progress and commits navigation only from didShow.
//! All calls below require the main thread, proven by `MainThreadMarker`.
mod action;
mod animator;
mod interaction;
mod sync;
use crate::{Engine, Node};
use objc2::{
    define_class, msg_send, rc::Retained, runtime::ProtocolObject, sel, DefinedClass,
    MainThreadMarker, MainThreadOnly, Message,
};
use objc2_core_foundation::{CGRect, CGSize};
use objc2_foundation::{NSArray, NSObjectProtocol, NSString};
use objc2_ui_kit::{
    NSDirectionalRectEdge, UIBarButtonItem, UIGestureRecognizerDelegate, UINavigationBar,
    UINavigationBarAppearance, UINavigationController, UINavigationControllerDelegate,
    UINavigationControllerOperation, UINavigationItemLargeTitleDisplayMode, UIScrollView,
    UIScrollViewContentInsetAdjustmentBehavior, UIView, UIViewController,
    UIViewControllerAnimatedTransitioning,
};
use std::{
    cell::{Cell, RefCell},
    collections::HashMap,
};

struct ScreenIvars {
    visible: Cell<bool>,
    root: Retained<UIView>,
    scroll: RefCell<Option<Retained<UIScrollView>>>,
    large: Cell<bool>,
    transition: Cell<animator::Spec>,
}

define_class!(
    #[unsafe(super(UIViewController))]
    #[thread_kind=MainThreadOnly]
    #[name="DotNativeScreenController"]
    #[ivars=ScreenIvars]
    struct ScreenController;
    unsafe impl NSObjectProtocol for ScreenController {}
    impl ScreenController {
        #[unsafe(method(loadView))]
        fn load_view(&self) {
            self.setView(Some(&self.ivars().root));
        }
        #[unsafe(method(viewWillAppear:))]
        fn appearing(&self, animated: bool) {
            // SAFETY: `self` is the live receiver of this overridden method and `viewWillAppear:`
            //         is declared by the superclass with exactly these argument and return types.
            unsafe { let _: () = msg_send![super(self), viewWillAppear: animated]; }
            self.configure_scroll();
        }
    }
);
impl ScreenController {
    #[allow(clippy::new_ret_no_self)]
    fn new(root: &UIView, mtm: MainThreadMarker) -> Retained<Self> {
        let allocated = Self::alloc(mtm).set_ivars(ScreenIvars {
            visible: Cell::new(true),
            root: root.retain(),
            scroll: RefCell::new(None),
            large: Cell::new(false),
            transition: Cell::new(animator::Spec::default()),
        });
        // SAFETY: `allocated` comes from `alloc` with ivars initialised on the main thread, so
        //         `init` is the valid next step and returns the initialised controller.
        unsafe { msg_send![super(allocated), init] }
    }

    fn configure_scroll(&self) {
        let scroll = self.ivars().scroll.borrow();
        self.setContentScrollView_forEdge(scroll.as_deref(), NSDirectionalRectEdge::Top);
        if let Some(scroll) = scroll.as_deref() {
            scroll.setScrollsToTop(true);
            scroll.setContentInsetAdjustmentBehavior(
                UIScrollViewContentInsetAdjustmentBehavior::Automatic,
            );
            scroll.setAlwaysBounceVertical(self.ivars().large.get());
        }
    }
}

pub(super) struct Ivars {
    id: u32,
    controller: Retained<UINavigationController>,
    pages: RefCell<HashMap<u32, Retained<UIViewController>>>,
    requested: RefCell<Vec<u32>>,
    transitioning: Cell<bool>,
    custom_animation: Cell<bool>,
    edge: RefCell<Option<Retained<objc2_ui_kit::UIPanGestureRecognizer>>>,
    interaction: RefCell<Option<Retained<objc2_ui_kit::UIPercentDrivenInteractiveTransition>>>,
    background: Cell<Option<[u8; 4]>>,
    headers: RefCell<HashMap<u32, (crate::protocol::HeaderOptions, bool)>>,
    /// Opcode 56: native back gestures report event 35 instead of popping.
    intercept: Cell<bool>,
}

define_class!(
    #[unsafe(super(UIView))]
    #[thread_kind=MainThreadOnly]
    #[name="DotNativeNavigationView"]
    #[ivars=Ivars]
    pub(super) struct NavigationView;
    unsafe impl NSObjectProtocol for NavigationView {
        #[unsafe(method(respondsToSelector:))]
        fn responds(&self, selector: objc2::runtime::Sel) -> bool {
            if selector == sel!(navigationController:animationControllerForOperation:fromViewController:toViewController:)
                || selector == sel!(navigationController:interactionControllerForAnimationController:) {
                self.ivars().custom_animation.get()
            // SAFETY: `self` is the live receiver of this overridden method and
            //         `respondsToSelector:` is declared by the superclass with exactly these
            //         argument and return types.
            } else { unsafe { msg_send![super(self), respondsToSelector: selector] } }
        }
    }
    unsafe impl UIGestureRecognizerDelegate for NavigationView {
        #[unsafe(method(gestureRecognizerShouldBegin:))]
        fn gesture_should_begin(&self, recognizer: &objc2_ui_kit::UIGestureRecognizer) -> bool {
            self.can_begin_back_pan(recognizer)
        }
    }
    unsafe impl UINavigationControllerDelegate for NavigationView {
        #[unsafe(method_id(navigationController:interactionControllerForAnimationController:))]
        fn interaction_controller(&self, _nav: &UINavigationController,
            _animator: &ProtocolObject<dyn UIViewControllerAnimatedTransitioning>
        ) -> Option<Retained<ProtocolObject<dyn objc2_ui_kit::UIViewControllerInteractiveTransitioning>>> {
            self.ivars().interaction.borrow().as_ref().map(|driver| ProtocolObject::from_retained(driver.clone()))
        }
        #[unsafe(method_id(navigationController:animationControllerForOperation:fromViewController:toViewController:))]
        fn animator(&self, _nav: &UINavigationController, operation: UINavigationControllerOperation,
            from: &UIViewController, to: &UIViewController
        ) -> Option<Retained<ProtocolObject<dyn UIViewControllerAnimatedTransitioning>>> {
            (|| {
            let forward = operation == UINavigationControllerOperation::Push;
            let screen = if forward { to } else { from }.downcast_ref::<ScreenController>()?;
            let spec = screen.ivars().transition.get();
            if spec.kind == 0 { return None; }
            Some(ProtocolObject::from_retained(animator::Animator::new(spec, forward, self.ivars().interaction.borrow().is_some(), self.mtm())))
            })()
        }
        #[unsafe(method(navigationController:willShowViewController:animated:))]
        fn will_show(&self, nav: &UINavigationController, page: &UIViewController, animated: bool) {
            if let Some(screen) = page.downcast_ref::<ScreenController>() {
                nav.setNavigationBarHidden_animated(!screen.ivars().visible.get(), animated);
            }
            if animated {
                self.ivars().transitioning.set(true);
                crate::events::emit(self.ivars().id, 6, 0., String::new());
            }
        }
        #[unsafe(method(navigationController:didShowViewController:animated:))]
        fn did_show(&self, nav: &UINavigationController, _page: &UIViewController, _animated: bool) {
            self.ivars().transitioning.set(false);
            self.ivars().interaction.borrow_mut().take();
            self.sync_gestures();
            // A cancelled swipe reports the original depth: managed ownership
            // stays intact. No C# callbacks occur reentrantly inside UIKit.
            crate::events::emit(self.ivars().id, 5, nav.viewControllers().count() as f32, String::new());
        }
    }
    impl NavigationView {
        #[unsafe(method(dotnativeBackPan:))]
        fn back_pan(&self, gesture: &objc2_ui_kit::UIPanGestureRecognizer) {
            self.handle_back_pan(gesture);
        }
        #[unsafe(method(layoutSubviews))]
        fn layout_subviews(&self) {
            // SAFETY: `self` is the live receiver of this overridden method and `layoutSubviews` is
            //         declared by the superclass with exactly these argument and return types.
            unsafe { let _: () = msg_send![super(self), layoutSubviews]; }
            let view = self.ivars().controller.view().expect("navigation controller view");
            view.setFrame(self.bounds());
        }
        #[unsafe(method(didMoveToWindow))]
        fn moved(&self) {
            // SAFETY: `self` is the live receiver of this overridden method and `didMoveToWindow`
            //         is declared by the superclass with exactly these argument and return types.
            unsafe { let _: () = msg_send![super(self), didMoveToWindow]; }
            let nav = &self.ivars().controller;
            if self.window().is_none() {
                nav.willMoveToParentViewController(None);
                if let Some(view) = nav.view() { view.removeFromSuperview(); }
                nav.removeFromParentViewController();
                return;
            }
            if nav.parentViewController().is_some() { return; }
            let mut next = self.nextResponder();
            while let Some(responder) = next {
                if let Some(parent) = responder.downcast_ref::<UIViewController>() {
                    parent.addChildViewController(nav);
                    let child_view = nav.view().expect("navigation controller view");
                    child_view.setFrame(self.bounds());
                    self.addSubview(&child_view);
                    nav.didMoveToParentViewController(Some(parent));
                    break;
                }
                next = responder.nextResponder();
            }
        }
    }
);

impl NavigationView {
    #[allow(clippy::new_ret_no_self)]
    pub(super) fn new(id: u32, mtm: MainThreadMarker) -> Retained<Self> {
        let nav = UINavigationController::new(mtm);
        nav.navigationBar().setPrefersLargeTitles(true);
        let allocated = Self::alloc(mtm).set_ivars(Ivars {
            id,
            controller: nav,
            pages: RefCell::new(HashMap::new()),
            requested: RefCell::new(Vec::new()),
            transitioning: Cell::new(false),
            custom_animation: Cell::new(false),
            edge: RefCell::new(None),
            interaction: RefCell::new(None),
            background: Cell::new(None),
            headers: RefCell::new(HashMap::new()),
            intercept: Cell::new(false),
        });
        let view: Retained<Self> =
            // SAFETY: `allocated` comes from `alloc` with every ivar initialised, so the superclass
            //         designated initialiser `initWithFrame:` is the required next step; it returns
            //         the initialised instance.
            unsafe { msg_send![super(allocated), initWithFrame: CGRect::ZERO] };
        // SAFETY: `controller` is the live UINavigationController owned by the view just
        //         initialised; its delegate property is weak and the delegate is the view itself,
        //         which implements the protocol.
        unsafe {
            view.ivars()
                .controller
                .setDelegate(Some(ProtocolObject::from_ref(&*view)));
        }
        view.install_gesture();
        view
    }
}

pub(super) fn bar_height(width: f32, mtm: MainThreadMarker) -> f32 {
    let bar = UINavigationBar::initWithFrame(UINavigationBar::alloc(mtm), CGRect::ZERO);
    bar.sizeThatFits(CGSize::new(width as _, 0.)).height as f32
}
