//! Picker (Spinner), DatePicker (field + Date/TimePickerDialog), WebView
//! (android.webkit.WebView) and AlertDialog presentation for Android.
//! See docs/native-controls.md for the contract.
use super::{on_main_thread, Bridge, Registry, M};
use crate::engine::{NodeTree, Scene};
use crate::{
    native_controls::{self as nc, Action, DateSpec, Widget},
    Kind, Node, PresentDelta, Result,
};
use jni::{
    objects::{JClass, JObject, JObjectArray, JString, JValue},
    sys::{jboolean, jdouble, jint, JNI_FALSE, JNI_TRUE},
    JNIEnv,
};
use std::{cell::RefCell, collections::HashMap, sync::Arc};

#[derive(Default)]
struct State {
    /// Logical node id -> the id the Java NodeView reports (rows can be rebound).
    java_ids: HashMap<u32, u32>,
    /// Java id -> date spec, read by `dateSelected` outside a flush.
    dates: HashMap<u32, DateSpec>,
    /// Logical ids of registered web views.
    webs: HashMap<u32, u32>,
}
thread_local! { static STATE: RefCell<State> = RefCell::new(State::default()); }

fn java_id(id: u32) -> u32 {
    STATE.with(|s| s.borrow().java_ids.get(&id).copied().unwrap_or(id))
}

/// Called when row recycling moves the native view of `old` to `new`.
pub(super) fn rebind(old: u32, new: u32) {
    STATE.with(|s| {
        let mut s = s.borrow_mut();
        let physical = s.java_ids.remove(&old).unwrap_or(old);
        s.java_ids.insert(new, physical);
        if let Some(physical) = s.webs.remove(&old) {
            s.webs.insert(new, physical);
        }
    });
}

/// Called when an evicted parked view is destroyed: its entry survived the
/// removal of its node so that a revival could re-key it.
pub(super) fn forget(id: u32) {
    STATE.with(|s| {
        s.borrow_mut().java_ids.remove(&id);
    });
}

pub(super) fn reset() {
    STATE.with(|s| {
        let mut s = s.borrow_mut();
        for physical in s.webs.values() {
            nc::unregister_web(*physical);
        }
        *s = State::default();
    });
}

/// Measurement stand-in: Java measures a Spinner with the longest label for
/// pickers and a formatted sample for date fields (text = mode).
pub(super) fn measure_node(n: &Node) -> Node {
    let mut node = n.clone();
    node.text = match &n.widget {
        Widget::Picker(spec) => spec
            .items
            .iter()
            .chain(std::iter::once(&spec.placeholder))
            .max_by_key(|s| s.chars().count())
            .cloned()
            .unwrap_or_else(|| Arc::from("")),
        _ if n.kind == Kind::DatePicker => Arc::from(n.widget.date().mode.to_string()),
        _ => n.text.clone(),
    };
    node
}

fn strings<'a>(env: &mut JNIEnv<'a>, b: &Bridge, values: &[Arc<str>]) -> Result<JObjectArray<'a>> {
    let array = env.new_object_array(values.len() as i32, b.string_class(), JObject::null())?;
    for (index, value) in values.iter().enumerate() {
        let text = env.new_string(&**value)?;
        env.set_object_array_element(&array, index as i32, &text)?;
        env.delete_local_ref(text)?;
    }
    Ok(array)
}

impl Registry {
    /// Applies retained widget state; runs before `applied` is replaced.
    pub(super) fn sync_native_controls(
        &mut self,
        env: &mut JNIEnv,
        e: &Scene,
        delta: &PresentDelta,
        ids: &[u32],
    ) -> Result<()> {
        let b = self.bridge.clone();
        // Forget removed date pickers and web views.
        STATE.with(|s| {
            let mut s = s.borrow_mut();
            if delta.full {
                let gone: Vec<u32> = s
                    .webs
                    .keys()
                    .filter(|id| e.node(**id).is_none())
                    .copied()
                    .collect();
                for id in gone {
                    if let Some(physical) = s.webs.remove(&id) {
                        nc::unregister_web(physical);
                    }
                }
                let live: std::collections::HashSet<u32> = e
                    .nodes()
                    .map(|(id, _)| s.java_ids.get(&id).copied().unwrap_or(id))
                    .collect();
                s.dates.retain(|id, _| live.contains(id));
                s.java_ids.retain(|id, _| e.node(*id).is_some());
            } else {
                for id in &delta.removed {
                    if let Some(physical) = s.webs.remove(id) {
                        nc::unregister_web(physical);
                    }
                    // Date pickers are never row-recycled, so their date entry is
                    // keyed by their own id (the physical id equals the logical id).
                    s.dates.remove(id);
                    // A parked view keeps its Java id until it is revived
                    // (`rebind`) or evicted (`forget`).
                    if !self.pool.holds(*id) {
                        s.java_ids.remove(id);
                    }
                }
            }
        });
        for &id in ids {
            let Some(n) = e.node(id) else { continue };
            if !matches!(n.kind, Kind::Picker | Kind::DatePicker | Kind::WebView) {
                continue;
            }
            let old = self.applied.get(&id);
            let Some(view) = self.views.get(&id) else {
                continue;
            };
            env.with_local_frame(16, |env| -> Result<()> {
                match n.kind {
                    Kind::Picker if old.is_none_or(|o| o.widget != n.widget) => {
                        let empty = nc::PickerSpec {
                            selected: -1,
                            style: nc::PICKER_MENU,
                            placeholder: Arc::from(""),
                            items: Arc::from([]),
                        };
                        let spec = n.widget.picker().unwrap_or(&empty);
                        let placeholder = env.new_string(&*spec.placeholder)?;
                        let items = strings(env, &b, &spec.items)?;
                        b.host(
                            env,
                            M::Picker,
                            id,
                            &[
                                JValue::Object(view.as_obj()),
                                JValue::Int(spec.selected),
                                JValue::Int(spec.style as i32),
                                JValue::Object(&placeholder),
                                JValue::Object(&items),
                            ],
                        )?;
                    }
                    Kind::DatePicker => {
                        let spec = n.widget.date();
                        STATE.with(|s| s.borrow_mut().dates.insert(java_id(id), spec));
                        if old.is_none_or(|o| o.widget != n.widget) {
                            let millis = |v: i64| spec.unix_millis(v) as i64;
                            b.host(
                                env,
                                M::DatePicker,
                                id,
                                &[
                                    JValue::Object(view.as_obj()),
                                    JValue::Int(spec.mode as i32),
                                    JValue::Int(spec.style as i32),
                                    JValue::Long(millis(spec.value)),
                                    JValue::Bool(spec.min.is_some() as u8),
                                    JValue::Long(spec.min.map_or(0, millis)),
                                    JValue::Bool(spec.max.is_some() as u8),
                                    JValue::Long(spec.max.map_or(0, millis)),
                                ],
                            )?;
                        }
                    }
                    Kind::WebView => {
                        let web = n.widget.web();
                        let previous = old.map(|o| o.widget.web());
                        let physical = java_id(id);
                        nc::register_web(physical, web.clone());
                        STATE.with(|s| s.borrow_mut().webs.insert(id, physical));
                        if previous.as_ref().is_none_or(|p| {
                            p.javascript != web.javascript
                                || p.restrict != web.restrict
                                || p.hosts != web.hosts
                        }) {
                            b.host(
                                env,
                                M::WebPolicy,
                                id,
                                &[
                                    JValue::Object(view.as_obj()),
                                    JValue::Bool(web.javascript as u8),
                                ],
                            )?;
                        }
                        if previous.as_ref().is_none_or(|p| p.bridge != web.bridge) {
                            let name = env.new_string(&*web.bridge)?;
                            b.host(
                                env,
                                M::WebBridge,
                                id,
                                &[JValue::Object(view.as_obj()), JValue::Object(&name)],
                            )?;
                        }
                        if previous.as_ref().is_none_or(|p| {
                            p.revision != web.revision
                                || p.source != web.source
                                || p.content != web.content
                                || p.base_url != web.base_url
                        }) {
                            if web.source == nc::SOURCE_URL {
                                nc::approve_once(physical, &web.content);
                            }
                            let content = env.new_string(&*web.content)?;
                            let base = env.new_string(&*web.base_url)?;
                            b.host(
                                env,
                                M::WebSource,
                                id,
                                &[
                                    JValue::Object(view.as_obj()),
                                    JValue::Int(web.source as i32),
                                    JValue::Object(&content),
                                    JValue::Object(&base),
                                ],
                            )?;
                        }
                    }
                    _ => (),
                }
                Ok(())
            })?;
        }
        Ok(())
    }

    /// Presents committed imperative requests after views are synchronized.
    pub(super) fn run_actions(&mut self, env: &mut JNIEnv, actions: Vec<Action>) -> Result<()> {
        let b = self.bridge.clone();
        for action in actions {
            env.with_local_frame(16, |env| -> Result<()> {
                match action {
                    Action::ShowDialog(dialog) => {
                        let title = env.new_string(&dialog.title)?;
                        let message = env.new_string(&dialog.message)?;
                        let placeholder = env.new_string(&dialog.placeholder)?;
                        let initial = env.new_string(&dialog.initial)?;
                        let roles: Vec<i32> =
                            dialog.buttons.iter().map(|b| b.role as i32).collect();
                        let role_array = env.new_int_array(roles.len() as i32)?;
                        env.set_int_array_region(&role_array, 0, &roles)?;
                        let labels: Vec<Arc<str>> = dialog
                            .buttons
                            .iter()
                            .map(|b| Arc::from(b.label.as_str()))
                            .collect();
                        let labels = strings(env, &b, &labels)?;
                        b.host(
                            env,
                            M::ShowDialog,
                            0,
                            &[
                                JValue::Int(dialog.request as i32),
                                JValue::Int(dialog.style as i32),
                                JValue::Bool(dialog.input as u8),
                                JValue::Bool(dialog.secure as u8),
                                JValue::Object(&title),
                                JValue::Object(&message),
                                JValue::Object(&placeholder),
                                JValue::Object(&initial),
                                JValue::Object(&role_array),
                                JValue::Object(&labels),
                            ],
                        )?;
                    }
                    Action::DismissDialog(request) => {
                        b.host(env, M::DismissDialog, 0, &[JValue::Int(request as i32)])?;
                    }
                    Action::Evaluate {
                        id,
                        request,
                        script,
                    } => match self.views.get(&id) {
                        Some(view) => {
                            let script = env.new_string(&script)?;
                            b.host(
                                env,
                                M::WebEvaluate,
                                id,
                                &[
                                    JValue::Object(view.as_obj()),
                                    JValue::Int(request as i32),
                                    JValue::Object(&script),
                                ],
                            )?;
                        }
                        None => nc::emit_script(id, request, false, "web view not found"),
                    },
                    Action::WebCommand {
                        id,
                        command,
                        argument,
                    } => {
                        if let Some(view) = self.views.get(&id) {
                            if command == nc::WEB_LOAD_APPROVED {
                                nc::approve_once(java_id(id), &argument);
                            }
                            let argument = env.new_string(&argument)?;
                            b.host(
                                env,
                                M::WebCommand,
                                id,
                                &[
                                    JValue::Object(view.as_obj()),
                                    JValue::Int(command as i32),
                                    JValue::Object(&argument),
                                ],
                            )?;
                        }
                    }
                }
                Ok(())
            })?;
        }
        Ok(())
    }
}

fn read(env: &mut JNIEnv, text: &JString) -> Option<String> {
    if text.is_null() {
        return None;
    }
    env.get_string(text).ok().map(String::from)
}

/// Main-frame navigation decision for `WebViewClient.shouldOverrideUrlLoading`.
#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_webNavigation(
    mut env: JNIEnv,
    _class: JClass,
    id: jint,
    url: JString,
) -> jboolean {
    if !on_main_thread("webNavigation") {
        return JNI_FALSE;
    }
    match read(&mut env, &url) {
        Some(url) if nc::decide_navigation(id as u32, &url) => JNI_TRUE,
        _ => JNI_FALSE,
    }
}

/// Whether the page currently at `url` may post bridge messages.
#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_webBridgeAllows(
    mut env: JNIEnv,
    _class: JClass,
    id: jint,
    url: JString,
) -> jboolean {
    if !on_main_thread("webBridgeAllows") {
        return JNI_FALSE;
    }
    match read(&mut env, &url) {
        Some(url) if nc::bridge_allows(id as u32, &url) => JNI_TRUE,
        _ => JNI_FALSE,
    }
}

/// A date/time dialog result in Unix milliseconds; normalized by the node's spec.
#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_dateSelected(
    _env: JNIEnv,
    _class: JClass,
    id: jint,
    millis: jdouble,
) {
    if !on_main_thread("dateSelected") {
        return;
    }
    let spec = STATE.with(|s| s.borrow().dates.get(&(id as u32)).copied());
    if let Some(spec) = spec {
        let value = spec.from_unix_millis(millis);
        if value != spec.value {
            nc::emit_date(id as u32, value);
        }
    }
}
