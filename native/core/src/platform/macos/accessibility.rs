//! AppKit NSAccessibility mapping for semantics (opcode 50), actions (51),
//! announcements (52) and accessibility focus (53). Container nodes are
//! `DotNativeFlippedView`s whose overrides consult the state recorded here;
//! leaf nodes configure their real AppKit control.
use super::{Entry, Registry};
use crate::{
    accessibility::{self as a11y, event, role, Request},
    engine::Node,
    protocol::{AccessibilityActions, Semantics},
    Engine, Kind,
};
use objc2::{
    class, msg_send,
    rc::{Allocated, Retained},
    runtime::{AnyObject, Bool, Sel},
    sel,
};
use objc2_app_kit::NSView;
use objc2_foundation::{NSArray, NSString};
use std::{cell::RefCell, collections::HashMap};

#[link(name = "AppKit", kind = "framework")]
extern "C" {
    static NSAccessibilityAnnouncementRequestedNotification: &'static NSString;
    static NSAccessibilityAnnouncementKey: &'static NSString;
    static NSAccessibilityPriorityKey: &'static NSString;
    static NSAccessibilityLayoutChangedNotification: &'static NSString;
    static NSAccessibilityUIElementsKey: &'static NSString;
    fn NSAccessibilityPostNotificationWithUserInfo(
        element: *mut AnyObject,
        notification: &NSString,
        user_info: *mut AnyObject,
    );
    fn NSAccessibilityUnignoredChildren(original: *mut AnyObject) -> *mut AnyObject;
    fn NSAccessibilityUnignoredDescendant(element: *mut AnyObject) -> *mut AnyObject;
}

#[derive(Default)]
struct ViewState {
    id: u32,
    standard: u8,
    hide_children: bool,
    order: Option<Vec<Retained<NSView>>>,
    role_overridden: bool,
    value_overridden: bool,
}
thread_local! {
    static STATE: RefCell<HashMap<usize, ViewState>> = RefCell::new(HashMap::new());
}
fn key(view: &NSView) -> usize {
    view as *const NSView as usize
}

/// `accessibilityChildren` override: `None` defers to AppKit.
pub(super) fn children(view: &NSView) -> Option<Option<Retained<NSArray<AnyObject>>>> {
    let (hide, order) = STATE.with(|state| {
        let state = state.borrow();
        let entry = state.get(&key(view))?;
        Some((entry.hide_children, entry.order.clone()))
    })?;
    if hide {
        return Some(Some(NSArray::new()));
    }
    let order = order?;
    let views: Vec<&AnyObject> = order.iter().map(|v| v.as_ref() as &AnyObject).collect();
    let array = NSArray::from_slice(&views);
    // Ignored wrappers are replaced by their accessible descendants on each query.
    // SAFETY: `array` is a live NSArray for the whole call; the function takes and returns an NSArray.
    let unignored = unsafe {
        Retained::retain_autoreleased(NSAccessibilityUnignoredChildren(
            Retained::as_ptr(&array) as *mut AnyObject
        ))
    };
    // SAFETY: NSAccessibilityUnignoredChildren returns an NSArray of objects, the type the caller expects.
    Some(unignored.map(|value| unsafe { Retained::cast_unchecked(value) }))
}

pub(super) fn selector_allowed(view: &NSView, selector: Sel) -> Option<bool> {
    let bit = if selector == sel!(accessibilityPerformPress) {
        AccessibilityActions::ACTIVATE
    } else if selector == sel!(accessibilityPerformIncrement) {
        AccessibilityActions::INCREMENT
    } else if selector == sel!(accessibilityPerformDecrement) {
        AccessibilityActions::DECREMENT
    } else {
        return None;
    };
    Some(STATE.with(|state| {
        state
            .borrow()
            .get(&key(view))
            .is_some_and(|entry| entry.standard & bit != 0)
    }))
}

pub(super) fn perform(view: &NSView, bit: u8, kind: u32) -> bool {
    let id = STATE.with(|state| {
        state
            .borrow()
            .get(&key(view))
            .filter(|entry| entry.standard & bit != 0)
            .map(|entry| entry.id)
    });
    match id {
        Some(id) => {
            crate::events::emit(id, kind, 0., String::new());
            true
        }
        None => false,
    }
}

fn target(entry: &Entry, kind: Kind) -> &NSView {
    match kind {
        Kind::Button => entry.button.as_deref().map(|b| b as &NSView),
        Kind::Text => entry.label.as_deref().map(|l| l as &NSView),
        Kind::RadioButton
        | Kind::TextField
        | Kind::Switch
        | Kind::Slider
        | Kind::Image
        | Kind::Icon => entry.extra.as_deref(),
        _ => None,
    }
    .unwrap_or(&entry.view)
}

fn mac_role(value: u8) -> Option<(&'static str, Option<&'static str>)> {
    Some(match value {
        role::BUTTON => ("AXButton", None),
        role::HEADER => ("AXHeading", None),
        role::LINK => ("AXLink", None),
        role::IMAGE => ("AXImage", None),
        role::TEXT => ("AXStaticText", None),
        role::CHECKBOX => ("AXCheckBox", None),
        role::SWITCH => ("AXCheckBox", Some("AXSwitch")),
        role::RADIO => ("AXRadioButton", None),
        role::SLIDER => ("AXSlider", None),
        role::TAB => ("AXRadioButton", Some("AXTabButton")),
        role::LIST => ("AXList", None),
        role::LIST_ITEM => ("AXGroup", None),
        role::PROGRESS => ("AXProgressIndicator", None),
        role::ALERT => ("AXGroup", Some("AXApplicationAlert")),
        _ => return None,
    })
}

fn default_role(node: &Node) -> (Option<&'static str>, Option<&'static str>) {
    match node.kind {
        Kind::Button => (Some("AXButton"), None),
        Kind::Text => (Some("AXStaticText"), None),
        Kind::TextField if node.text_input.password() => {
            (Some("AXTextField"), Some("AXSecureTextField"))
        }
        Kind::TextField => (Some("AXTextField"), None),
        Kind::Switch => (Some("AXCheckBox"), Some("AXSwitch")),
        Kind::Slider => (Some("AXSlider"), None),
        Kind::RadioButton => (Some("AXRadioButton"), None),
        Kind::Image | Kind::Icon => (Some("AXImage"), None),
        _ => (None, None),
    }
}

fn ns(value: &str) -> Retained<NSString> {
    NSString::from_str(value)
}
fn optional(value: &str) -> Option<Retained<NSString>> {
    (!value.is_empty()).then(|| ns(value))
}
fn number(value: isize) -> Retained<AnyObject> {
    // SAFETY: `numberWithInteger:` is an NSNumber class method taking one NSInteger, matching
    //         `isize`, and returning a retained NSNumber.
    unsafe { msg_send![class!(NSNumber), numberWithInteger: value] }
}

fn custom_actions(id: u32, actions: &AccessibilityActions) -> Option<Retained<AnyObject>> {
    if actions.custom.is_empty() {
        return None;
    }
    let items: Vec<Retained<AnyObject>> = actions
        .custom
        .iter()
        .enumerate()
        .map(|(index, name)| {
            let reported = name.to_string();
            let handler = block2::RcBlock::new(move || -> Bool {
                crate::events::emit(id, event::CUSTOM_ACTION, index as f32, reported.clone());
                Bool::YES
            });
            // SAFETY: `alloc` returns an uninitialised NSAccessibilityCustomAction that
            //         `initWithName:handler:` consumes; it takes a live NSString and a block, and
            //         the action retains the block.
            unsafe {
                let action: Allocated<AnyObject> =
                    msg_send![class!(NSAccessibilityCustomAction), alloc];
                msg_send![action, initWithName: &*ns(name), handler: &*handler]
            }
        })
        .collect();
    let refs: Vec<&AnyObject> = items.iter().map(|item| &**item).collect();
    Some(Retained::into_super(Retained::into_super(
        NSArray::from_slice(&refs),
    )))
}

fn apply_node(entry: &Entry, id: u32, node: &Node, label: &str) {
    let s = &node.semantics;
    let actions = &node.accessibility_actions;
    let target = target(entry, node.kind);
    let container = std::ptr::eq(target, &*entry.view);
    let hidden = s.has(Semantics::HIDDEN) || s.role == role::NONE;
    let merged = a11y::is_merged_container(node);
    let element = !hidden
        && (s.role != role::AUTO
            || merged
            || !label.is_empty()
            || !s.hint.is_empty()
            || !s.value.is_empty()
            || s.checked != 0
            || s.expanded != 0
            || s.live != 0
            || s.has(Semantics::SELECTED)
            || *actions != AccessibilityActions::default());
    let (role_overridden, value_overridden) = STATE.with(|state| {
        let mut state = state.borrow_mut();
        let view = state.entry(key(&entry.view)).or_default();
        view.id = id;
        view.standard = if container { actions.standard } else { 0 };
        view.hide_children = container && (hidden || merged);
        (view.role_overridden, view.value_overridden)
    });
    let mapped = mac_role(s.role).filter(|_| !hidden);
    // SAFETY: `target` is the live accessibility element (an NSView or cell) being configured;
    //         every setter takes a BOOL or an optional NSString or NSNumber created in this block,
    //         which live for each call.
    unsafe {
        let _: () =
            msg_send![target, setAccessibilityElement: if container { element } else { !hidden }];
        let (role_name, subrole) = match mapped {
            Some((role, subrole)) => (Some(role), subrole),
            None if container => (element.then_some("AXGroup"), None),
            None => default_role(node),
        };
        if mapped.is_some() || container || role_overridden {
            let role_name = role_name.map(ns);
            let subrole = subrole.map(ns);
            let _: () = msg_send![target, setAccessibilityRole: role_name.as_deref()];
            let _: () = msg_send![target, setAccessibilitySubrole: subrole.as_deref()];
        }
        let label = optional(label);
        let _: () = msg_send![target, setAccessibilityLabel: label.as_deref()];
        let hint = optional(&s.hint);
        let _: () = msg_send![target, setAccessibilityHelp: hint.as_deref()];
        let checkable = s.checked != 0
            && matches!(
                s.role,
                role::CHECKBOX | role::SWITCH | role::RADIO | role::TAB | role::AUTO
            );
        let value: Option<Retained<AnyObject>> = if checkable {
            Some(number(match s.checked {
                1 => 0,
                2 => 1,
                _ => 2,
            }))
        } else if !s.value.is_empty() {
            Some(Retained::into_super(Retained::into_super(ns(&s.value))))
        } else if s.role == role::HEADER && s.heading != 0 {
            Some(number(s.heading as isize))
        } else {
            None
        };
        if value.is_some() || container || value_overridden {
            let _: () = msg_send![target, setAccessibilityValue: value.as_deref()];
        }
        if container || s.has(Semantics::SELECTED) {
            let _: () = msg_send![target, setAccessibilitySelected: s.has(Semantics::SELECTED)];
        }
        let enabled = !s.has(Semantics::DISABLED) && node.enabled;
        let _: () = msg_send![target, setAccessibilityEnabled: enabled];
        if s.expanded != 0 || container {
            let _: () = msg_send![target, setAccessibilityExpanded: s.expanded == 2];
        }
        let custom = custom_actions(id, actions);
        let _: () = msg_send![target, setAccessibilityCustomActions: custom.as_deref()];
        if container {
            // Children may have changed visibility; refresh AppKit's cached tree.
            NSAccessibilityPostNotificationWithUserInfo(
                Retained::as_ptr(&entry.view) as *mut AnyObject,
                NSAccessibilityLayoutChangedNotification,
                std::ptr::null_mut(),
            );
        }
    }
    STATE.with(|state| {
        let mut state = state.borrow_mut();
        let view = state.entry(key(&entry.view)).or_default();
        view.role_overridden = mapped.is_some() || (role_overridden && container);
        view.value_overridden = value_overridden || checkable_or_value(s);
    });
}

fn checkable_or_value(s: &Semantics) -> bool {
    s.checked != 0 || !s.value.is_empty() || (s.role == role::HEADER && s.heading != 0)
}

fn announce(text: &str, assertive: bool) {
    // SAFETY: `sharedApplication` returns the live NSApplication; the two key and value arrays hold
    //         live objects and match `count: 2`; the notification receives pointers to objects
    //         retained by `app` and `info`, which outlive the call.
    unsafe {
        let app: Option<Retained<AnyObject>> = msg_send![class!(NSApplication), sharedApplication];
        let Some(app) = app else { return };
        let keys: [&AnyObject; 2] = [NSAccessibilityAnnouncementKey, NSAccessibilityPriorityKey];
        let text = ns(text);
        let priority = number(if assertive { 90 } else { 50 });
        let values: [&AnyObject; 2] = [&text, &priority];
        let info: Retained<AnyObject> = msg_send![
            class!(NSDictionary),
            dictionaryWithObjects: values.as_ptr(),
            forKeys: keys.as_ptr(),
            count: 2usize
        ];
        NSAccessibilityPostNotificationWithUserInfo(
            Retained::as_ptr(&app) as *mut AnyObject,
            NSAccessibilityAnnouncementRequestedNotification,
            Retained::as_ptr(&info) as *mut AnyObject,
        );
    }
}

fn focus(element: &NSView) {
    // SAFETY: `element` is a live NSView. `NSAccessibilityUnignoredDescendant` returns an
    //         unretained element or null, which is used immediately and falls back to `raw`; the
    //         key and value arrays hold live objects and match `count: 1`, and the notification
    //         receives a pointer to `info`, which outlives the call.
    unsafe {
        let raw = element as *const NSView as *mut AnyObject;
        let unignored = NSAccessibilityUnignoredDescendant(raw);
        let element = if unignored.is_null() { raw } else { unignored };
        let items = NSArray::from_slice(&[&*element]);
        let keys: [&AnyObject; 1] = [NSAccessibilityUIElementsKey];
        let values: [&AnyObject; 1] = [&items];
        let info: Retained<AnyObject> = msg_send![
            class!(NSDictionary),
            dictionaryWithObjects: values.as_ptr(),
            forKeys: keys.as_ptr(),
            count: 1usize
        ];
        NSAccessibilityPostNotificationWithUserInfo(
            element,
            NSAccessibilityLayoutChangedNotification,
            Retained::as_ptr(&info) as *mut AnyObject,
        );
    }
}

/// Compute the presentation plan before `Registry::sync` replaces `applied`.
pub(super) fn plan(
    registry: &Registry,
    previous: &crate::ids::SharedIdMap<std::sync::Arc<Node>>,
    engine: &Engine,
    delta: &crate::PresentDelta,
    recycled: &[(u32, u32)],
) -> a11y::Plan {
    // A password toggle replaces the NSTextField with a new control.
    let force = |_: u32, node: &Node, old: Option<&Node>| {
        node.kind == Kind::TextField
            && old.is_some_and(|old| old.text_input.password() != node.text_input.password())
    };
    if delta.full {
        return a11y::plan(previous, engine, recycled, force, true);
    }
    // Every node outside `created` and `changed` is pointer-identical to `applied`.
    let ids: Vec<u32> = delta
        .created
        .iter()
        .chain(delta.changed.iter())
        .copied()
        .collect();
    a11y::plan_scoped(
        previous,
        engine,
        recycled,
        force,
        true,
        Some(a11y::Candidates {
            ids: &ids,
            any_semantics: !registry.index.semantic.is_empty(),
        }),
    )
}

/// The accessibility state keys of a view that is being dropped.
pub(super) fn state_keys(entry: &Entry) -> impl Iterator<Item = usize> + '_ {
    std::iter::once(key(&entry.view)).chain(entry.document.as_deref().map(key))
}

pub(super) fn apply(registry: &Registry, engine: &Engine, plan: a11y::Plan, full: bool) {
    if !full {
        // Only views dropped by this sync can have lost their node. Forget them first:
        // a new view may reuse a dropped view's address.
        STATE.with(|state| {
            let mut state = state.borrow_mut();
            for dropped in &registry.dropped_views {
                state.remove(dropped);
            }
        });
    }
    let get = |id: u32| engine.node(id);
    for id in &plan.nodes {
        let (Some(node), Some(entry)) = (engine.node(*id), registry.entries.get(id)) else {
            continue;
        };
        apply_node(entry, *id, node, &a11y::label(&get, *id));
    }
    for parent in &plan.orders {
        let Some(entry) = registry.entries.get(parent) else {
            continue;
        };
        let holder = entry.document.as_deref().unwrap_or(&entry.view);
        let order = a11y::ordered_children(&get, *parent).map(|ids| {
            ids.iter()
                .filter_map(|id| registry.entries.get(id).map(|e| e.view.clone()))
                .collect::<Vec<_>>()
        });
        STATE.with(|state| {
            let mut state = state.borrow_mut();
            let view = state.entry(key(holder)).or_default();
            view.id = *parent;
            view.order = order;
        });
    }
    for request in a11y::take_requests() {
        match request {
            Request::Announce {
                text, assertive, ..
            } => announce(&text, assertive),
            Request::Focus(id) => {
                if let (Some(node), Some(entry)) = (engine.node(id), registry.entries.get(&id)) {
                    focus(target(entry, node.kind));
                }
            }
        }
    }
    if full {
        STATE.with(|state| {
            state
                .borrow_mut()
                .retain(|_, view| engine.node(view.id).is_some())
        });
    }
}
