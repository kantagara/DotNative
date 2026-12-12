//! GTK4 accessibility mapping (GTK 4.8 API): labels, descriptions, value text,
//! heading level, states and construct-time roles. Announcements, focus moves,
//! traversal order and custom actions need GTK 4.10+/4.14 and stay no-ops.
use super::Registry;
use crate::{
    accessibility::{self as a11y, role},
    engine::Node,
    protocol::Semantics,
    Engine, PresentDelta,
};
use gtk::{prelude::*, AccessibleProperty, AccessibleRole, AccessibleState, AccessibleTristate};
use std::{
    collections::{HashMap, HashSet},
    sync::Arc,
};

pub(super) fn map_role(role: u8) -> Option<AccessibleRole> {
    Some(match role {
        role::BUTTON => AccessibleRole::Button,
        role::HEADER => AccessibleRole::Heading,
        role::LINK => AccessibleRole::Link,
        role::IMAGE => AccessibleRole::Img,
        role::TEXT => AccessibleRole::Label,
        role::CHECKBOX => AccessibleRole::Checkbox,
        role::SWITCH => AccessibleRole::Switch,
        role::RADIO => AccessibleRole::Radio,
        role::SLIDER => AccessibleRole::Slider,
        role::TAB => AccessibleRole::Tab,
        role::LIST => AccessibleRole::List,
        role::LIST_ITEM => AccessibleRole::ListItem,
        role::PROGRESS => AccessibleRole::ProgressBar,
        role::ALERT => AccessibleRole::Alert,
        role::NONE => AccessibleRole::Presentation,
        _ => return None,
    })
}

/// GTK 4.8 exposes `accessible-role` as construct-only. Build the widget with
/// the role so AT-SPI sees it; later updates cannot change the role.
pub(super) fn widget_with_role<T>(role: u8) -> T
where
    T: gtk::glib::object::IsA<gtk::glib::Object> + gtk::glib::object::IsClass,
{
    let mut builder = gtk::glib::Object::builder::<T>();
    if let Some(role) = map_role(role) {
        builder = builder.property("accessible-role", role);
    }
    builder.build()
}

/// `a11y::plan` for what `delta` names instead of every node (the shared
/// plan still serves a full delta). The changed nodes are `created` and
/// `changed` (a node outside them is the identical `Arc<Node>`), deletions are
/// `removed`, ancestors come from the engine's parent index, and
/// `semantic_nodes` stands in for "some live node has semantics". GTK passes
/// `live = false` to the shared plan, so announcements are not planned here.
pub(super) fn plan(
    previous: &imbl::HashMap<u32, Arc<Node>>,
    engine: &Engine,
    recycled: &[(u32, u32)],
    delta: &PresentDelta,
    semantic_nodes: usize,
) -> a11y::Plan {
    if delta.full {
        return a11y::plan(previous, engine, recycled, |_, _, _| false, false);
    }
    let plan = plan_delta(previous, engine, recycled, delta, semantic_nodes);
    // Debug builds cross-check the incremental plan against the full scan.
    debug_assert_eq!(
        plan,
        a11y::plan(previous, engine, recycled, |_, _, _| false, false),
        "incremental accessibility plan differs from the full plan"
    );
    plan
}

fn plan_delta(
    previous: &imbl::HashMap<u32, Arc<Node>>,
    engine: &Engine,
    recycled: &[(u32, u32)],
    delta: &PresentDelta,
    semantic_nodes: usize,
) -> a11y::Plan {
    let moved: HashMap<u32, u32> = recycled.iter().map(|(old, new)| (*new, *old)).collect();
    let base = |id: u32| previous.get(moved.get(&id).unwrap_or(&id)).map(Arc::as_ref);
    let mut changed = Vec::new();
    let mut interesting = semantic_nodes > 0;
    for id in delta.created.iter().chain(&delta.changed) {
        let Some(node) = engine.node(*id) else {
            continue;
        };
        let old = base(*id);
        if old.is_some_and(|old| std::ptr::eq(old, node)) {
            continue;
        }
        interesting |= old.is_some_and(a11y::has_semantics);
        changed.push(*id);
    }
    // Deleted nodes can still affect a surviving merged ancestor or order.
    let deleted = delta
        .removed
        .iter()
        .any(|id| !recycled.iter().any(|(old, _)| old == id));
    let mut plan = a11y::Plan::default();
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
            None => a11y::has_semantics(node),
        };
        if semantic_change {
            nodes.insert(*id);
        }
        if old.is_none_or(|old| old.children != node.children) {
            orders.insert(*id);
        }
    }
    let get = |id: u32| engine.node(id);
    let old_get = |id: u32| previous.get(&id).map(Arc::as_ref);
    let visit = |start: u32, nodes: &mut HashSet<u32>, orders: &mut HashSet<u32>| {
        let mut current = Some(start);
        let mut depth = 0;
        while let Some(id) = current {
            let Some(node) = engine.node(id) else { break };
            if a11y::is_merged_container(node) {
                nodes.insert(id);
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
        if a11y::ordered_children(&get, parent) != a11y::ordered_children(&old_get, parent)
            || previous.get(&parent).is_none() && a11y::ordered_children(&get, parent).is_some()
        {
            plan.orders.push(parent);
        }
    }
    plan.nodes = nodes.into_iter().collect();
    plan.nodes.sort_unstable();
    plan.orders.sort_unstable();
    plan
}

fn text(widget: &gtk::Widget, property: AccessibleProperty, value: &str) {
    if value.is_empty() {
        widget.reset_property(property);
    } else {
        widget.update_property(&[match property {
            AccessibleProperty::Label => gtk::accessible::Property::Label(value),
            AccessibleProperty::Description => gtk::accessible::Property::Description(value),
            _ => gtk::accessible::Property::ValueText(value),
        }]);
    }
}

fn apply_node(registry: &Registry, engine: &Engine, id: u32, node: &Node) {
    let Some(entry) = registry.entries.get(&id) else {
        return;
    };
    let s = &node.semantics;
    let get = |id: u32| engine.node(id);
    let surface: gtk::Widget = entry.surface.clone().upcast();
    let target = entry.control.clone().unwrap_or_else(|| surface.clone());
    text(&target, AccessibleProperty::Label, &a11y::label(&get, id));
    text(&target, AccessibleProperty::Description, &s.hint);
    text(&target, AccessibleProperty::ValueText, &s.value);
    if s.role == role::HEADER && s.heading != 0 {
        target.update_property(&[gtk::accessible::Property::Level(s.heading as i32)]);
    } else {
        target.reset_property(AccessibleProperty::Level);
    }
    let merged_away = engine
        .node(entry.parent)
        .is_some_and(a11y::is_merged_container);
    surface.update_state(&[gtk::accessible::State::Hidden(
        s.has(Semantics::HIDDEN) || merged_away,
    )]);
    target.update_state(&[
        gtk::accessible::State::Disabled(s.has(Semantics::DISABLED) || !node.enabled),
        gtk::accessible::State::Busy(s.has(Semantics::BUSY)),
    ]);
    match s.checked {
        0 => target.reset_state(AccessibleState::Checked),
        value => target.update_state(&[gtk::accessible::State::Checked(match value {
            1 => AccessibleTristate::False,
            2 => AccessibleTristate::True,
            _ => AccessibleTristate::Mixed,
        })]),
    }
    target.update_state(&[
        gtk::accessible::State::Expanded(match s.expanded {
            0 => None,
            value => Some(value == 2),
        }),
        gtk::accessible::State::Selected(s.has(Semantics::SELECTED).then_some(true)),
    ]);
}

pub(super) fn apply(registry: &Registry, engine: &Engine, plan: a11y::Plan) {
    for id in &plan.nodes {
        let Some(node) = engine.node(*id) else {
            continue;
        };
        apply_node(registry, engine, *id, node);
        // Merging hides (and un-merging restores) the children's subtrees.
        if node.kind.is_container() {
            for child in &node.children {
                if let Some(child_node) = engine.node(*child) {
                    apply_node(registry, engine, *child, child_node);
                }
            }
        }
    }
    // No GTK 4.8 API for announcements or accessibility focus; drop them.
    a11y::take_requests();
}
