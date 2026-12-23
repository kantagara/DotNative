//! Images. Their pixels follow the frames: Java decodes only what a view can show.
use crate::platform::android::{Bridge, Registry, M};
use crate::{
    engine::{Frame, NodeTree, Scene},
    Kind, Node, Result,
};
use jni::{
    objects::{JObject, JValue},
    JNIEnv,
};
use std::sync::Arc;

/// `ImageFit.None` shows the pixels of the source one to one.
const FIT_NONE: u8 = 3;

/// One image on its way to a view.
struct Picture<'a> {
    method: M,
    data: &'a Arc<[u8]>,
    /// Sent along with a background; an image view has its own call for it.
    fit: Option<u8>,
    size: (f32, f32),
}

/// The logical size a decoded image has to cover.
fn needed_size(fit: u8, frame: &Frame) -> (f32, f32) {
    match fit {
        FIT_NONE => (f32::INFINITY, f32::INFINITY),
        _ => (frame.width, frame.height),
    }
}

fn picture<'a>(old: Option<&Node>, n: &'a Node, frame: &Frame) -> Option<Picture<'a>> {
    if n.kind == Kind::Image {
        let changed = old.is_none_or(|old| old.image != n.image || old.image_fit != n.image_fit);
        return changed.then(|| Picture {
            method: M::Image,
            data: &n.image,
            fit: None,
            size: needed_size(n.image_fit, frame),
        });
    }
    let changed = old.is_none_or(|old| {
        old.background_image != n.background_image || old.background_fit != n.background_fit
    });
    (n.kind.is_container() && changed).then(|| Picture {
        method: M::BackgroundImage,
        data: &n.background_image,
        fit: Some(n.background_fit),
        size: needed_size(n.background_fit, frame),
    })
}

impl Registry {
    /// The nodes whose frame got larger, which may need more pixels. Call before
    /// the new frames are applied.
    pub(super) fn grown(&self, frames: &[(u32, Frame)]) -> Vec<u32> {
        let larger = |(id, new): &&(u32, Frame)| {
            self.frames
                .get(id)
                .is_some_and(|old| new.width > old.width || new.height > old.height)
        };
        frames.iter().filter(larger).map(|(id, _)| *id).collect()
    }
    pub(super) fn sync_images(
        &self,
        env: &mut JNIEnv,
        b: &Bridge,
        e: &Scene,
        touched: &[u32],
        grown: &[u32],
    ) -> Result<()> {
        for &id in touched {
            let Some(n) = e.node(id) else { continue };
            let old = self.applied.get(&id);
            if old.is_some_and(|old| std::ptr::eq(&**old, n)) {
                continue;
            }
            self.sync_picture(
                env,
                b,
                e,
                id,
                picture(old.map(|old| &**old), n, &e.frame(id)?),
            )?;
        }
        for &id in grown {
            let Some(n) = e.node(id) else { continue };
            let shown = picture(None, n, &e.frame(id)?).filter(|p| !p.data.is_empty());
            self.sync_picture(env, b, e, id, shown)?;
        }
        Ok(())
    }
    /// A view without a size gets its image when it has one. Removing an image needs no size.
    fn sync_picture(
        &self,
        env: &mut JNIEnv,
        b: &Bridge,
        e: &Scene,
        id: u32,
        picture: Option<Picture>,
    ) -> Result<()> {
        let Some(picture) = picture else {
            return Ok(());
        };
        let frame = e.frame(id)?;
        let visible = frame.width > 0. && frame.height > 0.;
        if visible || picture.data.is_empty() {
            self.set_image(env, b, id, &picture)?;
        }
        Ok(())
    }
    /// Sends an image to Java by interned id. Java answers whether its decoded
    /// bitmap cache can serve it; only on a miss are the bytes copied across JNI,
    /// so a scrolled-in row that shows a known thumbnail costs one cheap call. A
    /// miss can never show a wrong image: the bytes are sent before the call is
    /// considered done.
    fn set_image(&self, env: &mut JNIEnv, b: &Bridge, id: u32, picture: &Picture) -> Result<()> {
        if self.offer_image(env, b, id, picture, &JObject::null())? {
            return Ok(());
        }
        let bytes = JObject::from(env.byte_array_from_slice(picture.data)?);
        if self.offer_image(env, b, id, picture, &bytes)? {
            return Ok(());
        }
        Err(crate::Error::Tree(
            "Android image cache rejected image data",
        ))
    }
    fn offer_image(
        &self,
        env: &mut JNIEnv,
        b: &Bridge,
        id: u32,
        picture: &Picture,
        bytes: &JObject,
    ) -> Result<bool> {
        let key = crate::engine::blobs::id(picture.data);
        let mut args = vec![
            JValue::Object(self.views[&id].as_obj()),
            JValue::Long(key as i64),
            JValue::Object(bytes),
        ];
        args.extend(picture.fit.map(|fit| JValue::Int(fit as i32)));
        args.extend([JValue::Float(picture.size.0), JValue::Float(picture.size.1)]);
        Ok(b.host(env, picture.method, id, &args)?.z()?)
    }
    /// Image fit is applied after every node has been configured.
    pub(super) fn sync_image_fit(
        &self,
        env: &mut JNIEnv,
        b: &Bridge,
        e: &Scene,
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
        e: &Scene,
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
