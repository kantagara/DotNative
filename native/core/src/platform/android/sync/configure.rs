//! Phase 4: per-node properties of the box itself (text, style, visual, typography).
use crate::platform::android::{color, face_weight, Bridge, Registry, M};
use crate::{Kind, Node, Result};
use jni::{objects::JValue, JNIEnv};

impl Registry {
    /// Applies everything that changed on `n`, in the order the host expects.
    pub(super) fn configure_node(
        &self,
        env: &mut JNIEnv,
        b: &Bridge,
        id: u32,
        n: &Node,
    ) -> Result<()> {
        self.configure_box(env, b, id, n)?;
        self.configure_widgets(env, b, id, n)?;
        self.configure_content(env, b, id, n)
    }
    fn configure_box(&self, env: &mut JNIEnv, b: &Bridge, id: u32, n: &Node) -> Result<()> {
        if self.applied.get(&id).is_none_or(|o| {
            o.text != n.text
                || o.style != n.style
                || o.extended_layout != n.extended_layout
                || o.padding() != n.padding()
        }) {
            let text = env.new_string(&*n.text)?;
            let s = n.style;
            b.host(
                env,
                M::Configure,
                id,
                &[
                    JValue::Object(self.views[&id].as_obj()),
                    JValue::Object(&text),
                    JValue::Float(n.padding()[0]),
                    JValue::Float(n.padding()[1]),
                    JValue::Float(n.padding()[2]),
                    JValue::Float(n.padding()[3]),
                    JValue::Int(color(s.background)),
                    JValue::Float(s.radius),
                    JValue::Int(color(s.foreground)),
                    JValue::Float(s.font_size),
                ],
            )?;
        }
        if self
            .applied
            .get(&id)
            .is_none_or(|old| !std::ptr::eq(&**old, n) && (old.gradient != n.gradient))
        {
            let g = n.gradient.as_ref();
            let count = g.map_or(0, |g| g.stops.len());
            let offsets = env.new_float_array(count as i32)?;
            let colors = env.new_int_array(count as i32)?;
            if let Some(g) = g {
                env.set_float_array_region(
                    &offsets,
                    0,
                    &g.stops.iter().map(|s| s.0).collect::<Vec<_>>(),
                )?;
                env.set_int_array_region(
                    &colors,
                    0,
                    &g.stops.iter().map(|s| color(s.1)).collect::<Vec<_>>(),
                )?;
            }
            b.host(
                env,
                M::Gradient,
                id,
                &[
                    JValue::Object(self.views[&id].as_obj()),
                    JValue::Object(&offsets),
                    JValue::Object(&colors),
                    JValue::Int(g.map_or(0, |g| g.kind as i32)),
                    JValue::Float(g.map_or(0., |g| g.start[0])),
                    JValue::Float(g.map_or(0., |g| g.start[1])),
                    JValue::Float(g.map_or(0., |g| g.end[0])),
                    JValue::Float(g.map_or(0., |g| g.end[1])),
                ],
            )?;
        }
        if self.applied.get(&id).is_none_or(|old| {
            !std::ptr::eq(&**old, n) && (old.behavior.visibility != n.behavior.visibility)
        }) {
            b.call(
                env,
                self.views[&id].as_obj(),
                M::SetVisibility,
                id,
                &[JValue::Int(if n.behavior.visibility == 0 {
                    0
                } else if n.behavior.visibility == 1 {
                    4
                } else {
                    8
                })],
            )?;
        }
        if self.applied.get(&id).is_none_or(|old| {
            !std::ptr::eq(&**old, n)
                && ({
                    old.font_revision != n.font_revision
                        || old.typography != n.typography
                        || old.resolved_flow != n.resolved_flow
                        || old.text != n.text
                        || old.style != n.style
                })
        }) {
            let t = &n.typography;
            let family = env.new_string(&*t.family)?;
            b.host(
                env,
                M::Typography,
                id,
                &[
                    JValue::Object(self.views[&id].as_obj()),
                    JValue::Object(&family),
                    JValue::Int(face_weight(n)),
                    JValue::Bool(t.italic as u8),
                    JValue::Int(n.text_alignment() as i32),
                    JValue::Int(t.max_lines),
                    JValue::Int(t.overflow as i32),
                    JValue::Float(t.letter_spacing),
                    JValue::Float(t.line_height),
                    JValue::Int(t.decoration as i32),
                ],
            )?;
        }
        if self
            .applied
            .get(&id)
            .is_none_or(|old| !std::ptr::eq(&**old, n) && (old.projection != n.projection))
        {
            let array = env.new_float_array(16)?;
            env.set_float_array_region(&array, 0, &n.projection)?;
            b.host(
                env,
                M::Projection,
                id,
                &[
                    JValue::Object(self.views[&id].as_obj()),
                    JValue::Object(&array),
                ],
            )?;
        }
        if self
            .applied
            .get(&id)
            .is_none_or(|old| !std::ptr::eq(&**old, n) && (old.resolved_flow != n.resolved_flow))
        {
            b.host(
                env,
                M::Direction,
                id,
                &[
                    JValue::Object(self.views[&id].as_obj()),
                    JValue::Bool(n.is_rtl() as u8),
                ],
            )?;
        }
        if n.kind != Kind::NavigationPage
            && self.applied.get(&id).is_none_or(|old| {
                !std::ptr::eq(&**old, n)
                    && ({
                        old.visual != n.visual
                            || old.style != n.style
                            || old.mirrored() != n.mirrored()
                    })
            })
        {
            let v = n.visual;
            let values = [
                v.opacity,
                v.border_width,
                v.shadow_blur,
                v.shadow_x,
                v.shadow_y,
                v.translate_x,
                v.translate_y,
                // RTL-mirrored icons flip about the view's center pivot.
                if n.mirrored() { -v.scale_x } else { v.scale_x },
                v.scale_y,
                v.rotation,
            ];
            let array = env.new_float_array(values.len() as i32)?;
            env.set_float_array_region(&array, 0, &values)?;
            b.host(
                env,
                M::Visual,
                id,
                &[
                    JValue::Object(self.views[&id].as_obj()),
                    JValue::Object(&array),
                    JValue::Int(color(v.border_color)),
                    JValue::Int(color(v.shadow_color)),
                    JValue::Bool(v.clip as u8),
                ],
            )?;
        }
        Ok(())
    }
}
