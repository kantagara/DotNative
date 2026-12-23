//! Android accessibility bridge. `NativeHost.semantics` installs an
//! AccessibilityDelegateCompat that maps roles, states and actions onto
//! AccessibilityNodeInfo; live regions use the native polite/assertive modes.
use super::{Registry, M, VM};
use crate::engine::{NodeTree, Scene};
use crate::{
    accessibility::{self as a11y, Request},
    Error, PresentDelta, Result,
};
use jni::{
    objects::{JObject, JValue},
    JNIEnv,
};

pub(super) fn plan(
    registry: &Registry,
    engine: &Scene,
    delta: &PresentDelta,
    recycled: &[(u32, u32)],
    previous: &crate::ids::SharedIdMap<std::sync::Arc<crate::Node>>,
) -> a11y::Plan {
    // Android announces live-region changes natively.
    if delta.full {
        return a11y::plan(previous, engine, recycled, |_, _, _| false, false);
    }
    // A node outside created and changed is pointer-identical to its predecessor.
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
        |_, _, _| false,
        false,
        Some(a11y::Candidates {
            ids: &ids,
            any_semantics: !registry.semantic.is_empty(),
        }),
    )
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

pub(super) fn apply(
    registry: &Registry,
    engine: &Scene,
    plan: a11y::Plan,
    requests: Vec<Request>,
) -> Result<()> {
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
