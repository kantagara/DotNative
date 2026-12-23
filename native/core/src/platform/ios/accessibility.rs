//! UIKit accessibility mapping for semantics (opcode 50), actions (51),
//! announcements (52) and accessibility focus (53). Container nodes use
//! `DotNativeAccessibleView` so VoiceOver activation, adjustment and focus
//! callbacks reach the event queue; leaf controls keep their native behavior.
//! All calls below require the main thread, proven by `MainThreadMarker`.
use super::NativeRegistry;
use crate::{
    accessibility::{self as a11y, event, role, Request},
    engine::Node,
    protocol::{AccessibilityActions, Semantics},
    Engine, Kind,
};
use objc2::{
    class, define_class, msg_send,
    rc::{Allocated, Retained},
    runtime::{AnyObject, Bool},
    MainThreadMarker, MainThreadOnly,
};
use objc2_core_foundation::CGRect;
use objc2_foundation::{NSArray, NSInteger, NSString};
use objc2_ui_kit::UIView;
use std::{cell::RefCell, collections::HashMap, sync::Arc};

#[link(name = "UIKit", kind = "framework")]
extern "C" {
    static UIAccessibilityTraitButton: u64;
    static UIAccessibilityTraitLink: u64;
    static UIAccessibilityTraitHeader: u64;
    static UIAccessibilityTraitImage: u64;
    static UIAccessibilityTraitStaticText: u64;
    static UIAccessibilityTraitSelected: u64;
    static UIAccessibilityTraitNotEnabled: u64;
    static UIAccessibilityTraitAdjustable: u64;
    static UIAccessibilityTraitUpdatesFrequently: u64;
    static UIAccessibilityAnnouncementNotification: u32;
    static UIAccessibilityLayoutChangedNotification: u32;
    static UIAccessibilitySpeechAttributeQueueAnnouncement: &'static NSString;
    fn UIAccessibilityPostNotification(notification: u32, argument: *mut AnyObject);
}

#[derive(Default)]
struct ViewState {
    id: u32,
    standard: u8,
    base_traits: Option<u64>,
    traits_overridden: bool,
}
thread_local! {
    static STATE: RefCell<HashMap<usize, ViewState>> = RefCell::new(HashMap::new());
}
fn key(view: &UIView) -> usize {
    view as *const UIView as usize
}
fn registered(view: &UIView, bit: u8) -> Option<u32> {
    STATE.with(|state| {
        state
            .borrow()
            .get(&key(view))
            .filter(|entry| bit == 0 || entry.standard & bit != 0)
            .map(|entry| entry.id)
    })
}

define_class!(
    /// Plain container view whose VoiceOver callbacks are routed to managed code.
    #[unsafe(super(UIView))]
    #[thread_kind = MainThreadOnly]
    #[name = "DotNativeAccessibleView"]
    pub(super) struct AccessibleView;
    impl AccessibleView {
        #[unsafe(method(accessibilityActivate))]
        fn activate(&self) -> bool {
            match registered(self, AccessibilityActions::ACTIVATE) {
                Some(id) => { crate::events::emit(id, event::ACTIVATE, 0., String::new()); true }
                // SAFETY: `self` is the live receiver of this overridden method and
                //         `accessibilityActivate` is declared by the superclass with exactly these
                //         argument and return types.
                None => unsafe { msg_send![super(self), accessibilityActivate] },
            }
        }
        #[unsafe(method(accessibilityIncrement))]
        fn increment(&self) {
            if let Some(id) = registered(self, AccessibilityActions::INCREMENT) {
                crate::events::emit(id, event::INCREMENT, 0., String::new());
            }
        }
        #[unsafe(method(accessibilityDecrement))]
        fn decrement(&self) {
            if let Some(id) = registered(self, AccessibilityActions::DECREMENT) {
                crate::events::emit(id, event::DECREMENT, 0., String::new());
            }
        }
        #[unsafe(method(accessibilityElementDidBecomeFocused))]
        fn focused(&self) {
            if let Some(id) = registered(self, 0) {
                crate::events::emit(id, event::FOCUS_CHANGED, 1., String::new());
            }
        }
        #[unsafe(method(accessibilityElementDidLoseFocus))]
        fn blurred(&self) {
            if let Some(id) = registered(self, 0) {
                crate::events::emit(id, event::FOCUS_CHANGED, 0., String::new());
            }
        }
    }
);
impl AccessibleView {
    pub(super) fn create(mtm: MainThreadMarker) -> Retained<UIView> {
        // SAFETY: `alloc` runs on the main thread (`mtm`) with the ivars set, and `initWithFrame:`
        //         is UIView's designated initialiser taking a CGRect.
        let view: Retained<Self> = unsafe {
            msg_send![super(Self::alloc(mtm).set_ivars(())), initWithFrame: CGRect::ZERO]
        };
        Retained::into_super(view)
    }
}

fn ns(value: &str) -> Retained<NSString> {
    NSString::from_str(value)
}
fn optional(value: &str) -> Option<Retained<NSString>> {
    (!value.is_empty()).then(|| ns(value))
}

fn custom_actions(id: u32, actions: &AccessibilityActions) -> Option<Retained<NSArray<AnyObject>>> {
    if actions.custom.is_empty() {
        return None;
    }
    let items: Vec<Retained<AnyObject>> = actions
        .custom
        .iter()
        .enumerate()
        .map(|(index, name)| {
            let reported = name.to_string();
            let handler = block2::RcBlock::new(move |_: *mut AnyObject| -> Bool {
                crate::events::emit(id, event::CUSTOM_ACTION, index as f32, reported.clone());
                Bool::YES
            });
            // SAFETY: `alloc` returns an uninitialised UIAccessibilityCustomAction that
            //         `initWithName:actionHandler:` consumes; it takes a live NSString and a block,
            //         and the action retains the block.
            unsafe {
                let action: Allocated<AnyObject> =
                    msg_send![class!(UIAccessibilityCustomAction), alloc];
                msg_send![action, initWithName: &*ns(name), actionHandler: &*handler]
            }
        })
        .collect();
    let refs: Vec<&AnyObject> = items.iter().map(|item| &**item).collect();
    Some(NSArray::from_slice(&refs))
}

fn role_traits(value: u8) -> u64 {
    // SAFETY: The `UIAccessibilityTrait*` values are immutable UIKit constants that are valid for
    //         the process lifetime.
    unsafe {
        match value {
            role::BUTTON | role::CHECKBOX | role::SWITCH | role::RADIO | role::TAB => {
                UIAccessibilityTraitButton
            }
            role::HEADER => UIAccessibilityTraitHeader,
            role::LINK => UIAccessibilityTraitLink,
            role::IMAGE => UIAccessibilityTraitImage,
            role::TEXT | role::ALERT => UIAccessibilityTraitStaticText,
            role::SLIDER => UIAccessibilityTraitAdjustable,
            role::PROGRESS => {
                UIAccessibilityTraitStaticText | UIAccessibilityTraitUpdatesFrequently
            }
            _ => 0,
        }
    }
}

fn apply_node(view: &UIView, id: u32, node: &Node, label: &str) {
    let s = &node.semantics;
    let actions = &node.accessibility_actions;
    let container = node.kind.is_container();
    let hidden = s.has(Semantics::HIDDEN);
    let presentational = s.role == role::NONE;
    let merged = a11y::is_merged_container(node);
    let leaf_default = !matches!(node.kind, Kind::Image | Kind::Icon | Kind::PlatformView);
    let element = if container {
        merged
    } else if presentational {
        false
    } else {
        leaf_default
            || s.role != role::AUTO
            || !label.is_empty()
            || *actions != AccessibilityActions::default()
    };
    let (base, overridden) = STATE.with(|state| {
        let mut state = state.borrow_mut();
        let entry = state.entry(key(view)).or_default();
        entry.id = id;
        entry.standard = if container { actions.standard } else { 0 };
        let base = *entry
            .base_traits
            // SAFETY: `view` is a live UIView and `accessibilityTraits` is a plain getter returning
            //         a UIAccessibilityTraits bit mask (u64).
            .get_or_insert_with(|| unsafe { msg_send![view, accessibilityTraits] });
        (base, entry.traits_overridden)
    });
    let mut traits = base | role_traits(s.role);
    // SAFETY: The `UIAccessibilityTrait*` values are immutable UIKit constants; `view` is a live
    //         UIView and the setters take a BOOL or the UIAccessibilityTraits mask built above.
    unsafe {
        if s.has(Semantics::SELECTED) || s.checked == 2 {
            traits |= UIAccessibilityTraitSelected;
        }
        if s.has(Semantics::DISABLED) {
            traits |= UIAccessibilityTraitNotEnabled;
        }
        if actions.standard & (AccessibilityActions::INCREMENT | AccessibilityActions::DECREMENT)
            != 0
        {
            traits |= UIAccessibilityTraitAdjustable;
        }
        let _: () = msg_send![view, setAccessibilityElementsHidden: hidden];
        let _: () = msg_send![view, setIsAccessibilityElement: element && !hidden];
        // Native controls compute traits dynamically; only pin them when needed.
        if traits != base || overridden {
            let _: () = msg_send![view, setAccessibilityTraits: traits];
            STATE.with(|state| {
                if let Some(entry) = state.borrow_mut().get_mut(&key(view)) {
                    entry.traits_overridden = traits != base;
                }
            });
        }
        let label = optional(label);
        let _: () = msg_send![view, setAccessibilityLabel: label.as_deref()];
        let hint = optional(&s.hint);
        let _: () = msg_send![view, setAccessibilityHint: hint.as_deref()];
        let value = optional(&s.value);
        let _: () = msg_send![view, setAccessibilityValue: value.as_deref()];
        if container {
            // List (2) and semantic group (4) containers announce their label on entry.
            let kind: NSInteger = if s.role == role::LIST {
                2
            } else if !merged && !s.label.is_empty() {
                4
            } else {
                0
            };
            let _: () = msg_send![view, setAccessibilityContainerType: kind];
        }
        let custom = custom_actions(id, actions);
        let _: () = msg_send![view, setAccessibilityCustomActions: custom.as_deref()];
    }
}

fn announce(text: &str, assertive: bool) {
    // SAFETY: UIKit bindings plus the UIAccessibilityPostNotification C function.
    // The argument pointer stays valid because `argument` is retained until the end
    // of the block, and the notification constants are UIKit's own statics. The
    // keys/values arrays outlive the NSDictionary constructor call that copies them.
    unsafe {
        let text = ns(text);
        let argument: Retained<AnyObject> = if assertive {
            Retained::into_super(Retained::into_super(text))
        } else {
            // Polite announcements wait for current speech instead of interrupting it.
            let yes: Retained<AnyObject> = msg_send![class!(NSNumber), numberWithBool: true];
            let keys: [&AnyObject; 1] = [UIAccessibilitySpeechAttributeQueueAnnouncement];
            let values: [&AnyObject; 1] = [&yes];
            let attributes: Retained<AnyObject> = msg_send![
                class!(NSDictionary),
                dictionaryWithObjects: values.as_ptr(),
                forKeys: keys.as_ptr(),
                count: 1usize
            ];
            let allocated: Allocated<AnyObject> = msg_send![class!(NSAttributedString), alloc];
            msg_send![allocated, initWithString: &*text, attributes: &*attributes]
        };
        UIAccessibilityPostNotification(
            UIAccessibilityAnnouncementNotification,
            Retained::as_ptr(&argument) as *mut AnyObject,
        );
    }
}

/// Drops the state kept for a view that is released with its node.
pub(super) fn forget(view: &UIView) {
    STATE.with(|state| {
        state.borrow_mut().remove(&key(view));
    });
}

/// A recycled view now presents the logical node `id`.
pub(super) fn rebind(view: &UIView, id: u32) {
    STATE.with(|state| {
        if let Some(entry) = state.borrow_mut().get_mut(&key(view)) {
            entry.id = id;
        }
    });
}

/// `previous` is the applied snapshot plus the nodes of revived views.
/// A full delta runs the shared whole-tree plan; otherwise the shared scoped plan
/// considers only the created and changed nodes (`visit.configure`). `registry.semantic_nodes` tracks how many
/// nodes carry semantics, replacing the "any node has semantics" scan.
pub(super) fn plan(
    registry: &mut NativeRegistry,
    engine: &Engine,
    delta: &crate::PresentDelta,
    visit: &super::delta::Visit,
    recycled: &[(u32, u32)],
    previous: &crate::ids::SharedIdMap<Arc<Node>>,
) -> a11y::Plan {
    // Multiline changes replace the UIKit editor class.
    let force = |_: u32, node: &Node, old: Option<&Node>| {
        node.kind == Kind::TextField
            && old.is_some_and(|old| old.text_input.multiline() != node.text_input.multiline())
    };
    if delta.full {
        registry.semantic_nodes = engine
            .nodes()
            .filter(|(_, node)| a11y::has_semantics(node))
            .count();
        return a11y::plan(previous, engine, recycled, force, true);
    }
    // The count follows the committed tree: add each created or changed node's
    // new state and subtract the state last applied under its id; removed ids
    // give theirs up.
    let applied = &registry.applied;
    let semantic = |node: Option<&Node>| usize::from(node.is_some_and(a11y::has_semantics));
    let mut count = registry.semantic_nodes;
    for id in &visit.configure {
        if let Some(node) = engine.node(*id) {
            count += semantic(Some(node));
            count = count.saturating_sub(semantic(applied.get(id).map(Arc::as_ref)));
        }
    }
    for id in &delta.removed {
        count = count.saturating_sub(semantic(applied.get(id).map(Arc::as_ref)));
    }
    registry.semantic_nodes = count;
    // Every node outside created and changed is pointer-identical to `applied`.
    a11y::plan_scoped(
        previous,
        engine,
        recycled,
        force,
        true,
        Some(a11y::Candidates {
            ids: &visit.configure,
            any_semantics: count > 0,
        }),
    )
}

pub(super) fn apply(registry: &NativeRegistry, engine: &Engine, plan: a11y::Plan, full: bool) {
    let get = |id: u32| engine.node(id);
    for id in &plan.nodes {
        if let (Some(node), Some(view)) = (engine.node(*id), registry.views.get(id)) {
            apply_node(view, *id, node, &a11y::label(&get, *id));
        }
    }
    for parent in &plan.orders {
        let Some(view) = registry.views.get(parent) else {
            continue;
        };
        let order = a11y::ordered_children(&get, *parent).map(|ids| {
            let views: Vec<&AnyObject> = ids
                .iter()
                .filter_map(|id| registry.views.get(id).map(|v| &***v as &AnyObject))
                .collect();
            NSArray::from_slice(&views)
        });
        // SAFETY: `view` is a live UIView and `order` an optional array of live accessibility
        //         elements that lives for the call; `setAccessibilityElements:` copies it.
        unsafe {
            let _: () = msg_send![&**view, setAccessibilityElements: order.as_deref()];
        }
    }
    for request in a11y::take_requests() {
        match request {
            Request::Announce {
                text, assertive, ..
            } => announce(&text, assertive),
            Request::Focus(id) => {
                if let Some(view) = registry.views.get(&id) {
                    // SAFETY: `view` is retained by the registry; UIKit only reads the pointer.
                    unsafe {
                        UIAccessibilityPostNotification(
                            UIAccessibilityLayoutChangedNotification,
                            Retained::as_ptr(view) as *mut AnyObject,
                        )
                    }
                }
            }
        }
    }
    // Incremental presents forget a deleted view's entry when the view is released.
    if full {
        STATE.with(|state| {
            state
                .borrow_mut()
                .retain(|_, entry| engine.node(entry.id).is_some())
        });
    }
}
