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
use std::sync::Arc;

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

/// The accessibility plan for what `delta` names. A full delta scans the whole
/// tree; otherwise only `created` and `changed` are candidates (any other node
/// is the identical `Arc<Node>`) and `semantic_nodes` stands in for "some live
/// node has semantics". GTK passes `live = false`, so no announcements.
pub(super) fn plan(
    previous: &crate::ids::SharedIdMap<Arc<Node>>,
    engine: &Engine,
    recycled: &[(u32, u32)],
    delta: &PresentDelta,
    semantic_nodes: usize,
) -> a11y::Plan {
    if delta.full {
        return a11y::plan(previous, engine, recycled, |_, _, _| false, false);
    }
    let ids: Vec<u32> = delta
        .created
        .iter()
        .chain(delta.changed.iter())
        .copied()
        .collect();
    let plan = a11y::plan_scoped(
        previous,
        engine,
        recycled,
        |_, _, _| false,
        false,
        Some(a11y::Candidates {
            ids: &ids,
            any_semantics: semantic_nodes > 0,
        }),
    );
    // Debug builds cross-check the scoped plan against the whole-tree plan.
    debug_assert_eq!(
        plan,
        a11y::plan(previous, engine, recycled, |_, _, _| false, false),
        "scoped accessibility plan differs from the full plan"
    );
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
