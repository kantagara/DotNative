//! Android accessibility bridge. `NativeHost.semantics` installs an
//! AccessibilityDelegateCompat that maps roles, states and actions onto
//! AccessibilityNodeInfo; live regions use the native polite/assertive modes.
use super::{Registry, M, VM};
use crate::{
    accessibility::{self as a11y, Request},
    Engine, Error, Node, PresentDelta, Result,
};
use jni::{
    objects::{JObject, JValue},
    JNIEnv,
};
use std::{
    collections::{HashMap, HashSet},
    sync::Arc,
};

pub(super) fn plan(
    registry: &Registry,
    engine: &Engine,
    delta: &PresentDelta,
    recycled: &[(u32, u32)],
) -> a11y::Plan {
    // Android announces live-region changes natively.
    if delta.full {
        return a11y::plan(&registry.applied, engine, recycled, |_, _, _| false, false);
    }
    plan_incremental(&registry.applied, engine, delta, recycled)
}

/// `a11y::plan` restricted to the nodes the delta names. The shared planner
/// compares every live node with the previous snapshot to find the changed
/// ones, and builds a parent map of the whole tree; here the changed set is
/// `created` plus `changed` (a node outside both is pointer-identical to its
/// predecessor) and parents come from `Engine::parent`. The result only
/// depends on that changed set, so it is identical, except that the shared
/// planner's whole-tree "nothing has semantics" early exit is not reproduced:
/// a recycled row whose old and new nodes both lack semantics is skipped here
/// instead of being sent default semantics it already has.
fn plan_incremental(
    previous: &imbl::HashMap<u32, Arc<Node>>,
    engine: &Engine,
    delta: &PresentDelta,
    recycled: &[(u32, u32)],
) -> a11y::Plan {
    let moved: HashMap<u32, u32> = recycled.iter().map(|(old, new)| (*new, *old)).collect();
    let base = |id: u32| previous.get(moved.get(&id).unwrap_or(&id)).map(Arc::as_ref);
    let changed: Vec<u32> = delta
        .created
        .iter()
        .chain(delta.changed.iter())
        .copied()
        .collect();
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
                        && (a11y::has_semantics(old) || a11y::has_semantics(node))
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
    let mut plan = a11y::Plan::default();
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

fn views<'local>(
    env: &mut JNIEnv<'local>,
    registry: &Registry,
    ids: &[u32],
) -> Result<JObject<'local>> {
    let present: Vec<_> = ids.iter().filter_map(|id| registry.views.get(id)).collect();
    let array = env.new_object_array(
        present.len() as i32,
        registry.bridge.view_class(),
        JObject::null(),
    )?;
    for (index, view) in present.iter().enumerate() {
        env.set_object_array_element(&array, index as i32, view.as_obj())?;
    }
    Ok(array.into())
}

pub(super) fn apply(registry: &Registry, engine: &Engine, plan: a11y::Plan) -> Result<()> {
    let requests = a11y::take_requests();
    if plan == a11y::Plan::default() && requests.is_empty() {
        return Ok(());
    }
    let get = |id: u32| engine.node(id);
    let vm = VM.get().ok_or(Error::Tree("Android VM unavailable"))?;
    super::context("accessibility", 0);
    let mut env = vm.get_env()?;
    let bridge = registry.bridge.clone();
    for id in &plan.nodes {
        let (Some(node), Some(view)) = (engine.node(*id), registry.views.get(id)) else {
            continue;
        };
        env.with_local_frame(16, |env: &mut JNIEnv| -> Result<()> {
            let s = &node.semantics;
            let label = env.new_string(a11y::label(&get, *id))?;
            let hint = env.new_string(&*s.hint)?;
            let value = env.new_string(&*s.value)?;
            let names = env.new_object_array(
                node.accessibility_actions.custom.len() as i32,
                bridge.string_class(),
                JObject::null(),
            )?;
            for (index, name) in node.accessibility_actions.custom.iter().enumerate() {
                let name = env.new_string(&**name)?;
                env.set_object_array_element(&names, index as i32, name)?;
            }
            let children = if node.kind.is_container() {
                views(env, registry, &node.children)?
            } else {
                JObject::null()
            };
            bridge.host(
                env,
                M::Semantics,
                *id,
                &[
                    JValue::Object(view.as_obj()),
                    JValue::Int(s.role as i32),
                    JValue::Int(s.heading as i32),
                    JValue::Int(s.checked as i32),
                    JValue::Int(s.expanded as i32),
                    JValue::Int(s.flags as i32),
                    JValue::Int(s.live as i32),
                    JValue::Object(&label),
                    JValue::Object(&hint),
                    JValue::Object(&value),
                    JValue::Int(node.accessibility_actions.standard as i32),
                    JValue::Object(&names),
                    JValue::Object(&children),
                    JValue::Bool(a11y::is_merged_container(node) as u8),
                ],
            )?;
            Ok(())
        })?;
    }
    for parent in &plan.orders {
        let Some(node) = engine.node(*parent) else {
            continue;
        };
        let ordered = a11y::ordered_children(&get, *parent);
        env.with_local_frame(8, |env: &mut JNIEnv| -> Result<()> {
            let children = views(env, registry, ordered.as_deref().unwrap_or(&node.children))?;
            bridge.host(
                env,
                M::AccessibilityOrder,
                *parent,
                &[
                    JValue::Object(&children),
                    JValue::Bool(ordered.is_some() as u8),
                ],
            )?;
            Ok(())
        })?;
    }
    for request in requests {
        env.with_local_frame(4, |env: &mut JNIEnv| -> Result<()> {
            match request {
                Request::Announce {
                    node,
                    assertive,
                    text,
                } => {
                    let text = env.new_string(text)?;
                    let none = JObject::null();
                    let view = registry
                        .views
                        .get(&node)
                        .map(|view| view.as_obj())
                        .unwrap_or(&none);
                    bridge.host(
                        env,
                        M::Announce,
                        node,
                        &[
                            JValue::Object(view),
                            JValue::Object(&text),
                            JValue::Bool(assertive as u8),
                        ],
                    )?;
                }
                Request::Focus(id) => {
                    if let Some(view) = registry.views.get(&id) {
                        bridge.host(
                            env,
                            M::AccessibilityFocus,
                            id,
                            &[JValue::Object(view.as_obj())],
                        )?;
                    }
                }
            }
            Ok(())
        })?;
    }
    Ok(())
}
