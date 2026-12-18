//! Kind 17 modal hosts presented by UIKit: full screen, or a page sheet with
//! UISheetPresentationController detents. Presentation is requested from the
//! committed tree; completion and user dismissal are reported as events 37/38.
//! Managed code removes the host only after UIKit reports the dismissal.
//! All calls below require the main thread, proven by `MainThreadMarker`.
use crate::{protocol::ModalOptions, Engine, Kind};
use block2::RcBlock;
use objc2::{
    define_class, msg_send,
    rc::Retained,
    runtime::{AnyClass, AnyObject},
    sel, DefinedClass, MainThreadMarker, MainThreadOnly, Message,
};
use objc2_core_foundation::{CGFloat, CGPoint, CGRect, CGSize};
use objc2_foundation::{NSArray, NSObjectProtocol, NSString};
use objc2_ui_kit::{UIEdgeInsets, UIView, UIViewController};
use std::{
    cell::{Cell, RefCell},
    collections::HashMap,
};

pub(super) struct Ivars {
    id: u32,
    root: Retained<UIView>,
    size: Cell<CGSize>,
    /// Presentation requested and not yet dismissed.
    presented: Cell<bool>,
    /// The current presentation request was acted on. A user dismissal must not
    /// re-present before managed code observes event 37 and clears the request.
    requested: Cell<bool>,
    confirm: Cell<bool>,
    identifiers: RefCell<Vec<Retained<NSString>>>,
    options: RefCell<Option<ModalOptions>>,
}

define_class!(
    #[unsafe(super(UIViewController))]
    #[thread_kind = MainThreadOnly]
    #[name = "DotNativeModalController"]
    #[ivars = Ivars]
    pub(super) struct ModalController;
    unsafe impl NSObjectProtocol for ModalController {}
    impl ModalController {
        #[unsafe(method(loadView))]
        fn load_view(&self) {
            let container = UIView::initWithFrame(UIView::alloc(self.mtm()), CGRect::ZERO);
            container.setClipsToBounds(true);
            container.addSubview(&self.ivars().root);
            self.setView(Some(&container));
        }
        #[unsafe(method(viewDidLayoutSubviews))]
        fn did_layout(&self) {
            // SAFETY: `self` is the live receiver of this overridden method and
            //         `viewDidLayoutSubviews` is declared by the superclass with exactly these
            //         argument and return types.
            unsafe { let _: () = msg_send![super(self), viewDidLayoutSubviews]; }
            self.place_root();
        }
        // UIAdaptivePresentationControllerDelegate (optional methods; UIKit checks
        // respondsToSelector:). Events are queued, never delivered reentrantly.
        #[unsafe(method(presentationControllerDidAttemptToDismiss:))]
        fn attempted(&self, _controller: &AnyObject) {
            if self.ivars().confirm.get() {
                crate::events::emit(self.ivars().id, 36, 0., String::new());
            }
        }
        #[unsafe(method(presentationControllerDidDismiss:))]
        fn dismissed(&self, _controller: &AnyObject) {
            self.ivars().presented.set(false);
            crate::events::emit(self.ivars().id, 37, 0., String::new());
        }
        // UISheetPresentationControllerDelegate.
        #[unsafe(method(sheetPresentationControllerDidChangeSelectedDetentIdentifier:))]
        fn detent_changed(&self, sheet: &AnyObject) {
            let selected: Option<Retained<NSString>> =
                // SAFETY: `sheet` is the live UISheetPresentationController of this controller;
                //         `selectedDetentIdentifier` is a plain getter returning an optional
                //         NSString.
                unsafe { msg_send![sheet, selectedDetentIdentifier] };
            let Some(selected) = selected else { return };
            if let Some(index) = self
                .ivars()
                .identifiers
                .borrow()
                .iter()
                .position(|id| id.isEqualToString(&selected))
            {
                crate::events::emit(self.ivars().id, 39, index as f32, String::new());
            }
        }
    }
);

impl ModalController {
    fn new(id: u32, root: &UIView, mtm: MainThreadMarker) -> Retained<Self> {
        let allocated = Self::alloc(mtm).set_ivars(Ivars {
            id,
            root: root.retain(),
            size: Cell::new(CGSize::ZERO),
            presented: Cell::new(false),
            requested: Cell::new(false),
            confirm: Cell::new(false),
            identifiers: RefCell::new(vec![]),
            options: RefCell::new(None),
        });
        // SAFETY: `allocated` comes from `alloc` with ivars initialised on the main thread, so
        //         `init` is the valid next step and returns the initialised controller.
        unsafe { msg_send![super(allocated), init] }
    }

    /// The engine lays the host out at the window viewport; keep it below the
    /// presented container's safe area (status bar for full-screen modals).
    fn place_root(&self) {
        let Some(view) = self.viewIfLoaded() else {
            return;
        };
        let inset: UIEdgeInsets = view.safeAreaInsets();
        self.ivars().root.setFrame(CGRect::new(
            CGPoint::new(inset.left, inset.top),
            self.ivars().size.get(),
        ));
    }

    fn configure(&self, options: &ModalOptions) {
        if self.ivars().options.borrow().as_ref() == Some(options) {
            return;
        }
        let drag = options.has(ModalOptions::DISMISS_ON_DRAG);
        let confirm = options.has(ModalOptions::CONFIRM_DISMISS);
        self.ivars().confirm.set(confirm && drag);
        // SAFETY: `self` is a live UIViewController on the main thread; the presentation setters
        //         take an NSInteger and a BOOL, `presentationController` returns an optional
        //         controller whose delegate property is weak, and `configure_sheet` is called only
        //         with the non-nil `sheetPresentationController`, after a `respondsToSelector:`
        //         check for the iOS 15 API.
        unsafe {
            if !self.ivars().presented.get() {
                // UIModalPresentationFullScreen / UIModalPresentationPageSheet.
                let style: isize = if options.style == 0 { 0 } else { 1 };
                let _: () = msg_send![self, setModalPresentationStyle: style];
            }
            // Interactive dismissal is disabled when not allowed, or when it must be
            // confirmed: UIKit then reports the attempt instead of dismissing.
            let _: () = msg_send![self, setModalInPresentation: !drag || confirm];
            let controller: Option<Retained<AnyObject>> = msg_send![self, presentationController];
            if let Some(controller) = &controller {
                let _: () = msg_send![controller, setDelegate: self];
            }
            if options.style == 1 && self.respondsToSelector(sel!(sheetPresentationController)) {
                let sheet: Option<Retained<AnyObject>> =
                    msg_send![self, sheetPresentationController];
                if let Some(sheet) = sheet {
                    self.configure_sheet(&sheet, options);
                }
            }
        }
        *self.ivars().options.borrow_mut() = Some(options.clone());
    }

    /// # Safety
    /// `sheet` must be this controller's non-nil `sheetPresentationController`. The
    /// detent class selectors used here are guarded by `respondsToSelector:` where newer
    /// than the minimum iOS version.
    unsafe fn configure_sheet(&self, sheet: &AnyObject, options: &ModalOptions) {
        let Some(class) = AnyClass::get(c"UISheetPresentationControllerDetent") else {
            return;
        };
        let custom: bool =
            msg_send![class, respondsToSelector: sel!(customDetentWithIdentifier:resolver:)];
        let mut detents: Vec<Retained<AnyObject>> = vec![];
        for (index, (kind, value)) in options.detents.iter().enumerate() {
            let detent: Retained<AnyObject> = match kind {
                0 => msg_send![class, mediumDetent],
                2 if custom => {
                    let identifier = NSString::from_str(&format!("dotnative.detent.{index}"));
                    let height = *value as CGFloat;
                    let resolver =
                        RcBlock::new(move |_context: *mut AnyObject| -> CGFloat { height });
                    msg_send![class, customDetentWithIdentifier: &*identifier, resolver: &*resolver]
                }
                // Fixed heights need iOS 16; earlier systems use the large detent.
                _ => msg_send![class, largeDetent],
            };
            detents.push(detent);
        }
        let identifiers: Vec<Retained<NSString>> = detents
            .iter()
            .map(|detent| msg_send![&**detent, identifier])
            .collect();
        let array = NSArray::from_retained_slice(&detents);
        let _: () = msg_send![sheet, setDetents: &*array];
        let _: () = msg_send![sheet, setPrefersGrabberVisible: options.has(ModalOptions::GRABBER)];
        let _: () = msg_send![sheet, setDelegate: self];
        if let Some(selected) = identifiers.get(options.selected as usize) {
            let current: Option<Retained<NSString>> = msg_send![sheet, selectedDetentIdentifier];
            if current
                .as_deref()
                .is_none_or(|current| !current.isEqualToString(selected))
            {
                let _: () = msg_send![sheet, setSelectedDetentIdentifier: &**selected];
            }
        }
        *self.ivars().identifiers.borrow_mut() = identifiers;
    }

    fn dismiss(&self, animated: bool, report: bool) {
        self.ivars().presented.set(false);
        let id = self.ivars().id;
        let done = RcBlock::new(move || {
            if report {
                crate::events::emit(id, 37, 0., String::new());
            }
        });
        // SAFETY: `self` is a live UIViewController; `dismissViewControllerAnimated:completion:`
        //         takes a BOOL and a block, and UIKit retains `done` until it runs.
        unsafe {
            let _: () =
                msg_send![self, dismissViewControllerAnimated: animated, completion: &*done];
        }
    }
}

/// Topmost controller able to present: the window root, following presented
/// controllers that are not already being dismissed.
fn presenter(host: &UIView) -> Option<Retained<UIViewController>> {
    let window = host.window()?;
    let mut top = window.rootViewController()?;
    loop {
        let next: Option<Retained<UIViewController>> =
            // SAFETY: `top` is a live UIViewController and `presentedViewController` is a plain
            //         getter returning an optional controller.
            unsafe { msg_send![&top, presentedViewController] };
        let Some(next) = next else { break };
        // SAFETY: `next` is a live UIViewController (checked non-nil above) and `isBeingDismissed`
        //         returns BOOL.
        let dismissing: bool = unsafe { msg_send![&next, isBeingDismissed] };
        if dismissing {
            break;
        }
        top = next;
    }
    Some(top)
}

pub(super) fn sync(
    modals: &mut HashMap<u32, Retained<ModalController>>,
    engine: &Engine,
    views: &HashMap<u32, Retained<UIView>>,
    host: &UIView,
    mtm: MainThreadMarker,
    hosts: &[u32],
) {
    // Hosts deleted by managed code: their dismissal was already reported (or the
    // whole stack was replaced), so dismiss silently.
    let removed: Vec<u32> = modals
        .keys()
        .copied()
        .filter(|id| engine.node(*id).is_none_or(|n| n.kind != Kind::ModalHost))
        .collect();
    for id in removed {
        if let Some(controller) = modals.remove(&id) {
            if controller.ivars().presented.get() {
                controller.dismiss(false, false);
            }
        }
    }
    // `hosts` are the touched hosts. A host whose presentation is still pending
    // (no window yet at the last sync) is retried although unchanged.
    let mut visit: Vec<u32> = hosts.to_vec();
    visit.extend(modals.iter().filter_map(|(id, controller)| {
        let pending = engine
            .node(*id)
            .is_some_and(|n| n.modal.presented() && !controller.ivars().requested.get());
        pending.then_some(*id)
    }));
    visit.sort_unstable();
    visit.dedup();
    for id in visit {
        let Some(node) = engine.node(id).filter(|n| n.kind == Kind::ModalHost) else {
            continue;
        };
        let Some(root) = views.get(&id) else { continue };
        let controller = modals
            .entry(id)
            .or_insert_with(|| ModalController::new(id, root, mtm));
        if let Ok(frame) = engine.frame(id) {
            controller
                .ivars()
                .size
                .set(CGSize::new(frame.width as CGFloat, frame.height as CGFloat));
            controller.place_root();
        }
        controller.configure(&node.modal);
        let animated = node.modal.has(ModalOptions::ANIMATED);
        if !node.modal.presented() {
            controller.ivars().requested.set(false);
        }
        if node.modal.presented() && !controller.ivars().requested.get() {
            // Without a window (startup) the request stays pending until a later
            // sync; managed recovery covers a presentation that never happens.
            let Some(presenter) = presenter(host) else {
                continue;
            };
            controller.ivars().presented.set(true);
            controller.ivars().requested.set(true);
            let done = RcBlock::new(move || crate::events::emit(id, 38, 0., String::new()));
            // SAFETY: `presenter` and `controller` are live UIViewControllers on the main thread;
            //         `presentViewController:animated:completion:` takes a controller, a BOOL and a
            //         block, and UIKit retains `done` until it runs.
            unsafe {
                let _: () = msg_send![&presenter, presentViewController: &**controller, animated: animated, completion: &*done];
            }
        } else if !node.modal.presented() && controller.ivars().presented.get() {
            controller.dismiss(animated, true);
        }
    }
}
