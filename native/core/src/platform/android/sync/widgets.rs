//! Phase 4 (continued): controls, headers, navigation bars, scrolling, gestures.
use crate::platform::android::{color, Bridge, Registry, M};
use crate::{Kind, Node, Result};
use jni::{
    objects::{JObject, JValue},
    JNIEnv,
};

impl Registry {
    pub(super) fn configure_widgets(
        &self,
        env: &mut JNIEnv,
        b: &Bridge,
        id: u32,
        n: &Node,
    ) -> Result<()> {
        if matches!(
            n.kind,
            Kind::TextField | Kind::Switch | Kind::Slider | Kind::RadioButton
        ) && self
            .applied
            .get(&id)
            .is_none_or(|old| !std::ptr::eq(&**old, n) && (old.control != n.control))
        {
            let placeholder = env.new_string(&*n.control.placeholder)?;
            b.host(
                env,
                M::Control,
                id,
                &[
                    JValue::Object(self.views[&id].as_obj()),
                    JValue::Float(n.control.value),
                    JValue::Float(n.control.minimum),
                    JValue::Float(n.control.maximum),
                    JValue::Int(n.control.focus_revision as i32),
                    JValue::Bool(n.control.focus_requested as u8),
                    JValue::Object(&placeholder),
                ],
            )?;
        }
        if n.kind == Kind::TextField
            && self
                .applied
                .get(&id)
                .is_none_or(|old| !std::ptr::eq(&**old, n) && (old.text_input != n.text_input))
        {
            b.host(
                env,
                M::TextInput,
                id,
                &[
                    JValue::Object(self.views[&id].as_obj()),
                    JValue::Int(n.text_input.keyboard as i32),
                    JValue::Int(n.text_input.action as i32),
                    JValue::Int(n.text_input.capitalization as i32),
                    JValue::Int(n.text_input.autofill as i32),
                    JValue::Int(n.text_input.flags as i32),
                ],
            )?;
        }
        if n.kind == Kind::TextField
            && self.applied.get(&id).is_none_or(|old| {
                !std::ptr::eq(&**old, n) && (old.text_input != n.text_input || old.style != n.style)
            })
        {
            let mut hint = n.style.foreground;
            hint[3] = 153;
            b.host(
                env,
                M::HintColor,
                id,
                &[
                    JValue::Object(self.views[&id].as_obj()),
                    JValue::Int(color(n.text_input.placeholder_color.unwrap_or(hint))),
                ],
            )?;
        }
        if n.kind == Kind::NavigationHeader
            && self.applied.get(&id).is_none_or(|old| {
                !std::ptr::eq(&**old, n)
                    && ({ old.header != n.header || old.text != n.text || old.style != n.style })
            })
        {
            let labels = env.new_object_array(
                n.header.actions.len() as i32,
                b.string_class(),
                JObject::null(),
            )?;
            for (index, label) in n.header.actions.iter().enumerate() {
                let text = env.new_string(&**label)?;
                env.set_object_array_element(&labels, index as i32, &text)?;
                env.delete_local_ref(text)?;
            }
            let title = env.new_string(&*n.text)?;
            b.host(
                env,
                M::Header,
                id,
                &[
                    JValue::Object(self.views[&id].as_obj()),
                    JValue::Object(&title),
                    JValue::Bool(n.header.back_visible as u8),
                    JValue::Bool(n.header.can_pop as u8),
                    JValue::Int(n.header.leading as i32),
                    JValue::Object(&labels),
                    JValue::Int(color(n.style.foreground)),
                ],
            )?;
        }
        if n.kind == Kind::BottomNavigationBar
            && self.applied.get(&id).is_none_or(|old| {
                !std::ptr::eq(&**old, n) && (old.bottom_navigation != n.bottom_navigation)
            })
        {
            let labels = env.new_object_array(
                n.bottom_navigation.items.len() as i32,
                b.string_class(),
                JObject::null(),
            )?;
            let icons = env.new_int_array(n.bottom_navigation.items.len() as i32)?;
            let values: Vec<i32> = n
                .bottom_navigation
                .items
                .iter()
                .map(|(icon, _)| *icon as i32)
                .collect();
            env.set_int_array_region(&icons, 0, &values)?;
            for (index, (_, label)) in n.bottom_navigation.items.iter().enumerate() {
                let text = env.new_string(&**label)?;
                env.set_object_array_element(&labels, index as i32, &text)?;
                env.delete_local_ref(text)?;
            }
            b.host(
                env,
                M::BottomNavigation,
                id,
                &[
                    JValue::Object(self.views[&id].as_obj()),
                    JValue::Int(n.bottom_navigation.selected as i32),
                    JValue::Object(&labels),
                    JValue::Object(&icons),
                ],
            )?;
        }
        // Before the position: a list ignores the position of a corrected request.
        if let Some(anchor) = n.scroll_anchor.filter(|anchor| {
            self.applied
                .get(&id)
                .is_none_or(|old| old.scroll_anchor != Some(*anchor))
        }) {
            b.host(
                env,
                M::ScrollAnchor,
                id,
                &[
                    JValue::Object(self.views[&id].as_obj()),
                    JValue::Int(anchor.jump as i32),
                    JValue::Float(anchor.shift),
                    JValue::Float(anchor.tolerance),
                    JValue::Bool(anchor.end as u8),
                ],
            )?;
        }
        if n.kind == Kind::ScrollView
            && self.applied.get(&id).is_none_or(|old| {
                !std::ptr::eq(&**old, n) && (old.scroll_position != n.scroll_position)
            })
        {
            b.host(
                env,
                M::ScrollPosition,
                id,
                &[
                    JValue::Object(self.views[&id].as_obj()),
                    JValue::Int(n.scroll_position.0 as i32),
                    JValue::Float(n.scroll_position.1),
                    JValue::Bool(n.scroll_position.2 as u8),
                ],
            )?;
        }
        if n.kind == Kind::ScrollView
            && self.applied.get(&id).is_none_or(|old| {
                !std::ptr::eq(&**old, n)
                    && ({
                        old.contain_scroll != n.contain_scroll || old.scroll_axis != n.scroll_axis
                    })
            })
        {
            b.host(
                env,
                M::ScrollPolicy,
                id,
                &[
                    JValue::Object(self.views[&id].as_obj()),
                    JValue::Bool(n.contain_scroll as u8),
                    JValue::Int(n.scroll_axis as i32),
                ],
            )?;
        }
        self.sync_gestures(env, id, n)?;
        Ok(())
    }
    /// Opcodes 60-62: recognizers, pull-to-refresh and row swipe actions.
    fn sync_gestures(&self, env: &mut JNIEnv, id: u32, n: &Node) -> Result<()> {
        let b = &self.bridge;
        let old = self.applied.get(&id);
        let view = self.views[&id].as_obj();
        if old.is_none_or(|old| old.gestures != n.gestures) {
            let g = n.gestures;
            b.host(
                env,
                M::Gestures,
                id,
                &[
                    JValue::Object(view),
                    JValue::Int(g.mask as i32),
                    JValue::Int(g.tap_count as i32),
                    JValue::Float(g.long_press),
                    JValue::Int(g.pan_axis as i32),
                    JValue::Int(g.swipe as i32),
                    JValue::Int(g.flags as i32),
                ],
            )?;
        }
        if n.kind == Kind::ScrollView
            && old.is_none_or(|old| old.refresh != n.refresh)
            && (old.is_some() || n.refresh.enabled)
        {
            b.host(
                env,
                M::RefreshControl,
                id,
                &[
                    JValue::Object(view),
                    JValue::Bool(n.refresh.enabled as u8),
                    JValue::Bool(n.refresh.refreshing as u8),
                ],
            )?;
        }
        if old.is_none_or(|old| old.swipe_actions != n.swipe_actions) {
            env.with_local_frame(16, |env| -> Result<()> {
                let actions: Vec<_> = n
                    .swipe_actions
                    .leading
                    .iter()
                    .chain(&n.swipe_actions.trailing)
                    .collect();
                let titles =
                    env.new_object_array(actions.len() as i32, b.string_class(), JObject::null())?;
                for (index, action) in actions.iter().enumerate() {
                    let title = env.new_string(&*action.title)?;
                    env.set_object_array_element(&titles, index as i32, title)?;
                }
                fn ints<'local>(
                    env: &mut JNIEnv<'local>,
                    values: Vec<i32>,
                ) -> Result<jni::objects::JIntArray<'local>> {
                    let array = env.new_int_array(values.len() as i32)?;
                    env.set_int_array_region(&array, 0, &values)?;
                    Ok(array)
                }
                let backgrounds = ints(env, actions.iter().map(|a| color(a.background)).collect())?;
                let foregrounds = ints(env, actions.iter().map(|a| color(a.foreground)).collect())?;
                let destructive =
                    ints(env, actions.iter().map(|a| a.destructive as i32).collect())?;
                b.host(
                    env,
                    M::SwipeActions,
                    id,
                    &[
                        JValue::Object(view),
                        JValue::Object(&titles),
                        JValue::Object(&backgrounds),
                        JValue::Object(&foregrounds),
                        JValue::Object(&destructive),
                        JValue::Int(n.swipe_actions.leading.len() as i32),
                    ],
                )?;
                Ok(())
            })?;
        }
        Ok(())
    }
}
