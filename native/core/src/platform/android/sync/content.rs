//! Phase 4 (continued): fonts, rich text, decoration and images.
use crate::platform::android::{color, font_axes, text_run_data, Bridge, Registry, M};
use crate::{Engine, Kind, Node, Result};
use jni::{
    objects::{JObject, JValue},
    JNIEnv,
};

impl Registry {
    pub(super) fn configure_content(
        &self,
        env: &mut JNIEnv,
        b: &Bridge,
        id: u32,
        n: &Node,
    ) -> Result<()> {
        if self
            .applied
            .get(&id)
            .is_none_or(|old| !std::ptr::eq(&**old, n) && (old.enabled != n.enabled))
        {
            b.host(
                env,
                M::Enabled,
                id,
                &[
                    JValue::Object(self.views[&id].as_obj()),
                    JValue::Bool(n.enabled as u8),
                ],
            )?;
        }
        if matches!(
            n.kind,
            Kind::Text | Kind::Button | Kind::TextField | Kind::RadioButton
        ) && self.applied.get(&id).is_none_or(|old| {
            !std::ptr::eq(&**old, n)
                && ({
                    old.font_axes != n.font_axes
                        || old.font_revision != n.font_revision
                        || old.typography != n.typography
                        || old.style != n.style
                        || old.text != n.text
                })
        }) {
            let axes = env.new_string(font_axes(n))?;
            b.host(
                env,
                M::FontVariations,
                id,
                &[
                    JValue::Object(self.views[&id].as_obj()),
                    JValue::Object(&axes),
                ],
            )?;
        }
        if n.kind == Kind::Text
            && self.applied.get(&id).is_none_or(|old| {
                !std::ptr::eq(&**old, n)
                    && ({
                        old.font_axes != n.font_axes
                            || old.text_runs != n.text_runs
                            || old.text != n.text
                            || old.style != n.style
                            || old.font_revision != n.font_revision
                            || old.typography != n.typography
                    })
            })
        {
            let runs = env.byte_array_from_slice(&text_run_data(n))?;
            b.host(
                env,
                M::RichText,
                id,
                &[
                    JValue::Object(self.views[&id].as_obj()),
                    JValue::Object(&runs),
                ],
            )?;
        }
        if self.applied.get(&id).is_none_or(|old| {
            !std::ptr::eq(&**old, n)
                && ({
                    old.decoration != n.decoration
                        || old.style.radius != n.style.radius
                        || old.visual.border_width != n.visual.border_width
                        || old.visual.border_color != n.visual.border_color
                })
        }) {
            let radii = n.decoration.corners.unwrap_or([n.style.radius; 4]);
            let borders = n.decoration.borders.map(|b| {
                b.unwrap_or(crate::protocol::BorderSide {
                    width: n.visual.border_width,
                    color: n.visual.border_color,
                    style: 0,
                })
            });
            let values = env.new_float_array(8)?;
            let mut data = [0.; 8];
            data[..4].copy_from_slice(&radii);
            data[4..].copy_from_slice(&borders.map(|b| b.width));
            env.set_float_array_region(&values, 0, &data)?;
            let colors = env.new_int_array(4)?;
            env.set_int_array_region(&colors, 0, &borders.map(|b| color(b.color)))?;
            let styles = env.new_int_array(4)?;
            env.set_int_array_region(&styles, 0, &borders.map(|b| b.style as i32))?;
            b.host(
                env,
                M::Decoration,
                id,
                &[
                    JValue::Object(self.views[&id].as_obj()),
                    JValue::Object(&values),
                    JValue::Object(&colors),
                    JValue::Object(&styles),
                ],
            )?;
        }
        if n.kind == Kind::Image
            && self
                .applied
                .get(&id)
                .is_none_or(|old| !std::ptr::eq(&**old, n) && (old.image != n.image))
        {
            self.set_image(env, b, id, M::Image, &n.image, None)?;
        }
        Ok(())
    }
    /// Sends an image to Java by interned id. Java answers whether its decoded
    /// bitmap cache still holds that id; only on a miss are the bytes copied
    /// across JNI, so a scrolled-in row that shows a known thumbnail costs one
    /// cheap call. A miss can never show a wrong image: the bytes are sent
    /// before the call is considered done.
    pub(super) fn set_image(
        &self,
        env: &mut JNIEnv,
        b: &Bridge,
        id: u32,
        method: M,
        image: &std::sync::Arc<[u8]>,
        fit: Option<i32>,
    ) -> Result<()> {
        let key = crate::engine::blobs::id(image);
        let view = self.views[&id].as_obj();
        let none = JObject::null();
        let mut bytes = None;
        for attempt in 0..2 {
            let data = match &bytes {
                Some(array) => array,
                None => &none,
            };
            let mut args = vec![
                JValue::Object(view),
                JValue::Long(key as i64),
                JValue::Object(data),
            ];
            if let Some(fit) = fit {
                args.push(JValue::Int(fit));
            }
            if b.host(env, method, id, &args)?.z()? {
                return Ok(());
            }
            if attempt == 0 {
                bytes = Some(JObject::from(env.byte_array_from_slice(image)?));
            }
        }
        Err(crate::Error::Tree(
            "Android image cache rejected image data",
        ))
    }
    /// Image fit is applied after every node has been configured.
    pub(super) fn sync_image_fit(
        &self,
        env: &mut JNIEnv,
        b: &Bridge,
        e: &Engine,
        ids: &[u32],
    ) -> Result<()> {
        for &id in ids {
            let Some(node) = e.node(id) else { continue };
            if node.kind == Kind::Image
                && self.applied.get(&id).is_none_or(|old| {
                    !std::ptr::eq(&**old, node) && (old.image_fit != node.image_fit)
                })
            {
                b.host(
                    env,
                    M::ImageFit,
                    id,
                    &[
                        JValue::Object(self.views[&id].as_obj()),
                        JValue::Int(node.image_fit as i32),
                    ],
                )?;
            }
        }
        Ok(())
    }
    pub(super) fn sync_image_tint(
        &self,
        env: &mut JNIEnv,
        b: &Bridge,
        e: &Engine,
        ids: &[u32],
    ) -> Result<()> {
        for &id in ids {
            let Some(node) = e.node(id) else { continue };
            if node.kind == Kind::Image
                && self.applied.get(&id).is_none_or(|old| {
                    !std::ptr::eq(&**old, node) && (old.image_tint != node.image_tint)
                })
            {
                let color = node.image_tint.unwrap_or([0; 4]);
                b.host(
                    env,
                    M::ImageTint,
                    id,
                    &[
                        JValue::Object(self.views[&id].as_obj()),
                        JValue::Bool(node.image_tint.is_some() as u8),
                        JValue::Int(i32::from_be_bytes([color[3], color[0], color[1], color[2]])),
                    ],
                )?;
            }
        }
        Ok(())
    }
}
