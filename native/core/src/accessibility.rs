//! Platform-neutral accessibility planning shared by the native adapters.
//!
//! Semantics (opcode 50) and actions (opcode 51) are retained node state.
//! Announcements (52) and accessibility-focus moves (53) are one-shot requests
//! queued only after a batch commits; adapters drain them after presentation.
// The engine queues announcements on every target, but the WinUI adapter does not
// present accessibility yet, so most of this module is unused there.
#![cfg_attr(
    not(any(
        test,
        target_os = "ios",
        target_os = "macos",
        target_os = "android",
        all(feature = "desktop", target_os = "linux")
    )),
    allow(dead_code)
)]
use crate::{
    engine::Node,
    engine::NodeTree,
    protocol::{AccessibilityActions, Command, Semantics},
    Kind,
};
use std::{
    cell::RefCell,
    collections::{HashMap, HashSet, VecDeque},
    sync::Arc,
};

// Wire value table shared with the managed side; each adapter uses a subset.
#[allow(dead_code)]
pub(crate) mod role {
    pub const AUTO: u8 = 0;
    pub const BUTTON: u8 = 1;
    pub const HEADER: u8 = 2;
    pub const LINK: u8 = 3;
    pub const IMAGE: u8 = 4;
    pub const TEXT: u8 = 5;
    pub const CHECKBOX: u8 = 6;
    pub const SWITCH: u8 = 7;
    pub const RADIO: u8 = 8;
    pub const SLIDER: u8 = 9;
    pub const TAB: u8 = 10;
    pub const LIST: u8 = 11;
    pub const LIST_ITEM: u8 = 12;
    pub const PROGRESS: u8 = 13;
    pub const ALERT: u8 = 14;
    pub const NONE: u8 = 15;
}

/// Event kinds reported by adapters (managed `NativeEventKind` 30-34); the values
/// live in `events::kinds`.
#[allow(dead_code)]
pub(crate) mod event {
    use crate::events::kinds;
    pub const ACTIVATE: u32 = kinds::EVENT_ACCESSIBILITY_ACTIVATE;
    pub const INCREMENT: u32 = kinds::EVENT_ACCESSIBILITY_INCREMENT;
    pub const DECREMENT: u32 = kinds::EVENT_ACCESSIBILITY_DECREMENT;
    pub const CUSTOM_ACTION: u32 = kinds::EVENT_ACCESSIBILITY_CUSTOM_ACTION;
    pub const FOCUS_CHANGED: u32 = kinds::EVENT_ACCESSIBILITY_FOCUS_CHANGED;
}

#[derive(Clone, Debug, PartialEq)]
pub(crate) enum Request {
    Announce {
        node: u32,
        assertive: bool,
        text: String,
    },
    Focus(u32),
}

const MAX_PENDING: usize = 32;
thread_local! {
    static REQUESTS: RefCell<VecDeque<Request>> = const { RefCell::new(VecDeque::new()) };
}

fn push(request: Request) {
    REQUESTS.with(|queue| {
        let mut queue = queue.borrow_mut();
        // Adapters without announcement support never drain; stay bounded.
        if queue.len() >= MAX_PENDING {
            queue.pop_front();
        }
        queue.push_back(request);
    });
}

/// Called by `Engine::flush` only after the batch committed.
pub(crate) fn queue_requests(commands: &[Command<'_>]) {
    for command in commands {
        match command {
            Command::Announce(node, assertive, text) => push(Request::Announce {
                node: *node,
                assertive: *assertive,
                text: (*text).to_owned(),
            }),
            Command::AccessibilityFocus(node) => push(Request::Focus(*node)),
            _ => (),
        }
    }
}

pub(crate) fn take_requests() -> Vec<Request> {
    REQUESTS.with(|queue| queue.borrow_mut().drain(..).collect())
}

/// Queue a live-region announcement computed by [`plan`].
pub(crate) fn announce_live(node: u32, assertive: bool, text: String) {
    push(Request::Announce {
        node,
        assertive,
        text,
    });
}

/// A container presented to assistive technology as one element. Its
/// descendants are hidden from the accessibility tree and their text is merged
/// into its label unless an explicit label is supplied.
pub(crate) fn is_merged_container(node: &Node) -> bool {
    let s = &node.semantics;
    node.kind.is_container()
        && !s.has(Semantics::HIDDEN)
        && s.role != role::NONE
        && (s.has(Semantics::MERGE)
            || node.accessibility_actions.standard != 0
            || matches!(
                s.role,
                role::BUTTON
                    | role::HEADER
                    | role::LINK
                    | role::IMAGE
                    | role::TEXT
                    | role::CHECKBOX
                    | role::SWITCH
                    | role::RADIO
                    | role::SLIDER
                    | role::TAB
                    | role::PROGRESS
            ))
}

pub(crate) fn has_semantics(node: &Node) -> bool {
    node.semantics != Semantics::default()
        || node.accessibility_actions != AccessibilityActions::default()
}

fn spoken_text<'a>(
    get: &impl Fn(u32) -> Option<&'a Node>,
    id: u32,
    out: &mut Vec<String>,
    depth: usize,
) {
    let Some(node) = get(id) else { return };
    if depth > 256 || node.semantics.has(Semantics::HIDDEN) {
        return;
    }
    if !node.semantics.label.is_empty() {
        out.push(node.semantics.label.to_string());
    } else if matches!(
        node.kind,
        Kind::Text | Kind::Button | Kind::RadioButton | Kind::TextField
    ) && !node.text.trim().is_empty()
    {
        out.push(node.text.to_string());
    } else {
        for child in &node.children {
            spoken_text(get, *child, out, depth + 1);
        }
    }
    if !node.semantics.value.is_empty() {
        out.push(node.semantics.value.to_string());
    }
}

/// Label presented natively: the explicit label, else merged descendant text for
/// merged containers, else empty (native controls keep their own title).
pub(crate) fn label<'a>(get: &impl Fn(u32) -> Option<&'a Node>, id: u32) -> String {
    let Some(node) = get(id) else {
        return String::new();
    };
    if !node.semantics.label.is_empty() {
        return node.semantics.label.to_string();
    }
    if !is_merged_container(node) {
        return String::new();
    }
    let mut parts = Vec::new();
    for child in &node.children {
        spoken_text(get, *child, &mut parts, 1);
    }
    parts.join(", ")
}

/// Text announced when a live region changes.
fn live_text<'a>(get: &impl Fn(u32) -> Option<&'a Node>, id: u32) -> String {
    let mut parts = Vec::new();
    spoken_text(get, id, &mut parts, 0);
    parts.join(", ")
}

/// Explicit traversal order for a parent's children, or `None` when no child
/// carries a sort key. Unkeyed children sort as key 0; ties keep tree order.
pub(crate) fn ordered_children<'a>(
    get: &impl Fn(u32) -> Option<&'a Node>,
    parent: u32,
) -> Option<Vec<u32>> {
    let node = get(parent)?;
    let key = |id: &u32| {
        get(*id)
            .filter(|n| n.semantics.has(Semantics::SORT_KEY))
            .map(|n| n.semantics.sort_key)
    };
    if !node.children.iter().any(|id| key(id).is_some()) {
        return None;
    }
    let mut order = node.children.clone();
    order.sort_by(|a, b| {
        key(a)
            .unwrap_or(0.)
            .partial_cmp(&key(b).unwrap_or(0.))
            .unwrap_or(std::cmp::Ordering::Equal)
    });
    Some(order)
}

/// Work for one presentation commit.
#[derive(Debug, Default, PartialEq)]
pub(crate) struct Plan {
    /// Nodes whose semantics, actions or effective label must be (re)applied.
    pub nodes: Vec<u32>,
    /// Parents whose explicit traversal order must be (re)applied or cleared.
    pub orders: Vec<u32>,
}

/// Compare the previously presented snapshot with the committed engine.
/// `recycled` are (old, new) native view transfers made in the same commit;
/// `force` marks nodes whose native element was replaced by the adapter.
/// Live-region text changes are queued as announcements when `live` is true
/// (adapters with native live regions pass false).
pub(crate) fn plan(
    previous: &crate::ids::SharedIdMap<Arc<Node>>,
    engine: &impl NodeTree,
    recycled: &[(u32, u32)],
    force: impl Fn(u32, &Node, Option<&Node>) -> bool,
    live: bool,
) -> Plan {
    plan_scoped(previous, engine, recycled, force, live, None)
}

/// The nodes a [`plan_scoped`] call may consider instead of the whole tree.
#[cfg_attr(not(target_os = "macos"), allow(dead_code))]
pub(crate) struct Candidates<'a> {
    /// Every live node that was created or whose value was replaced since
    /// `previous` (any other node is pointer-identical to its `previous` value).
    pub ids: &'a [u32],
    /// Whether any live node carries semantics or actions. Without that (and
    /// without a candidate whose old value had some) nothing is planned.
    pub any_semantics: bool,
}

/// [`plan`] over `candidates` only; `None` considers every node.
pub(crate) fn plan_scoped(
    previous: &crate::ids::SharedIdMap<Arc<Node>>,
    engine: &impl NodeTree,
    recycled: &[(u32, u32)],
    force: impl Fn(u32, &Node, Option<&Node>) -> bool,
    live: bool,
    candidates: Option<Candidates<'_>>,
) -> Plan {
    let moved: HashMap<u32, u32> = recycled.iter().map(|(old, new)| (*new, *old)).collect();
    let base = |id: u32| previous.get(moved.get(&id).unwrap_or(&id)).map(Arc::as_ref);
    let mut changed = Vec::new();
    let mut interesting = candidates.as_ref().is_some_and(|c| c.any_semantics);
    let scanned: Vec<(u32, &Node)> = match &candidates {
        Some(c) => c
            .ids
            .iter()
            .filter_map(|id| Some((*id, engine.node(*id)?)))
            .collect(),
        None => engine.nodes().collect(),
    };
    for (id, node) in scanned {
        let old = base(id);
        interesting |= candidates.is_none() && has_semantics(node);
        if old.is_some_and(|old| std::ptr::eq(old, node)) {
            continue;
        }
        interesting |= old.is_some_and(has_semantics);
        changed.push(id);
    }
    // Deleted nodes can still affect a surviving merged ancestor or order, but only through
    // their parents, which are candidates themselves; with no candidate nothing is planned,
    // so a scoped plan does not need to look for deletions.
    let deleted = candidates.is_none()
        && previous
            .keys()
            .any(|id| engine.node(*id).is_none() && !recycled.iter().any(|(old, _)| old == id));
    let mut plan = Plan::default();
    if !interesting || (changed.is_empty() && !deleted) {
        return plan;
    }
    let mut nodes = HashSet::new();
    let mut orders = HashSet::new();
    for id in &changed {
        let Some(node) = engine.node(*id) else {
            continue;
        };
        let old = base(*id);
        let semantic_change = match old {
            Some(old) => {
                old.semantics != node.semantics
                    || old.accessibility_actions != node.accessibility_actions
                    || moved.contains_key(id)
            }
            None => has_semantics(node),
        };
        if semantic_change || force(*id, node, old) && has_semantics(node) {
            nodes.insert(*id);
        }
        if old.is_none_or(|old| old.children != node.children) {
            orders.insert(*id);
        }
    }
    // The engine's parent index is the inverse of the child lists.
    let get = |id: u32| engine.node(id);
    let old_get = |id: u32| previous.get(&id).map(Arc::as_ref);
    let mut live_regions = HashSet::new();
    let mut visit = |start: u32, nodes: &mut HashSet<u32>, orders: &mut HashSet<u32>| {
        let mut current = Some(start);
        let mut depth = 0;
        while let Some(id) = current {
            let Some(node) = engine.node(id) else { break };
            if is_merged_container(node) {
                nodes.insert(id);
            }
            if node.semantics.live != 0 {
                live_regions.insert(id);
            }
            current = engine.parent(id);
            if depth == 0 {
                if let Some(parent) = current {
                    let old_key = base(start).map(|n| (n.semantics.flags, n.semantics.sort_key));
                    if old_key != Some((node.semantics.flags, node.semantics.sort_key)) {
                        orders.insert(parent);
                    }
                }
            }
            depth += 1;
            if depth > 257 {
                break;
            }
        }
    };
    for id in &changed {
        let Some(node) = engine.node(*id) else {
            continue;
        };
        // Style-only commits cannot change spoken text or traversal order.
        if base(*id).is_none_or(|old| {
            old.text != node.text
                || old.semantics != node.semantics
                || old.children != node.children
        }) {
            visit(*id, &mut nodes, &mut orders);
        }
    }
    // Parents of deleted children changed their child lists, so they are in
    // `changed` and their merged ancestors were visited above.
    for parent in orders {
        if ordered_children(&get, parent) != ordered_children(&old_get, parent)
            || previous.get(&parent).is_none() && ordered_children(&get, parent).is_some()
        {
            plan.orders.push(parent);
        }
    }
    if live {
        for id in live_regions {
            let Some(node) = engine.node(id) else {
                continue;
            };
            if previous.get(&id).is_none() || moved.contains_key(&id) {
                continue;
            }
            let text = live_text(&get, id);
            if !text.is_empty() && text != live_text(&old_get, id) {
                announce_live(id, node.semantics.live == 2, text);
            }
        }
    }
    plan.nodes = nodes.into_iter().collect();
    plan.nodes.sort_unstable();
    plan.orders.sort_unstable();
    plan
}

#[cfg(test)]
mod tests;
