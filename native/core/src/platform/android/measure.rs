//! The native measurer: text, image and control sizes come from `NativeHost`.
use super::{
    context, controls, err,
    values::{face_weight, font_axes, native_kind, text_run_data},
    Bridge, M, VM,
};
use crate::{AvailableSpace, Error, Kind, Measure, Node, Result, Size};
use jni::objects::{JFloatArray, JObject, JValue};
use std::{collections::HashMap, rc::Rc, sync::Arc};

pub(super) struct NativeMeasurer {
    pub(super) bridge: Rc<Bridge>,
    /// Encoded image intrinsic sizes keyed by payload identity. The Arc keeps the
    /// key address alive, so a reused allocation can never alias a stale entry.
    pub(super) image_sizes: HashMap<usize, (Arc<[u8]>, [f32; 2])>,
}
const MAX_CACHED_IMAGE_SIZES: usize = 512;
impl Measure for NativeMeasurer {
    fn adaptive_measure_cache(&self) -> bool {
        // Every cached content pins a whole Node. A feed of unique messages would
        // otherwise hold thousands of departed ones behind a 40-row window.
        true
    }
    fn width_only_text_measurement(&self) -> bool {
        // NativeHost.measure lays text and buttons out AT_MOST the effective width
        // with an UNSPECIFIED height. It never receives a height constraint, and a
        // known width takes the same path as an equal available one.
        true
    }
    fn validate_style(&self, node: &Node) -> Result<()> {
        if node.kind == Kind::DesktopNavigation {
            return Err(Error::Tree(
                "native desktop navigation requires macOS or Windows",
            ));
        }
        let Some(asset) = &node.font_asset else {
            return Ok(());
        };
        crate::font_assets::ensure_asset(asset, |asset| {
            let vm = VM.get().ok_or(Error::Tree("Android VM unavailable"))?;
            let mut env = vm.get_env().map_err(err)?;
            env.with_local_frame(8, |env| -> Result<Box<dyn std::any::Any>> {
                context("registerFont", 0);
                let family = env.new_string(&*asset.family)?;
                // The typeface reads the shared bytes in place through a direct buffer
                // (a byte[] plus a Java-side direct copy held two more copies of every
                // face). Registrations are never removed, and the returned reference
                // is stored with this one, so the memory outlives the typeface.
                let bytes = asset.data.clone();
                // SAFETY: the pointer/length describe `bytes`, which is never mutated.
                // Invariant: bytes handed to Java are never freed. On success the
                // returned box is stored with the registration; on any failure after
                // this point one clone is leaked on purpose (`mem::forget` below). The
                // leak is bounded by font_assets' registration budget (64 fonts, 32 MiB).
                let data =
                    unsafe { env.new_direct_byte_buffer(bytes.as_ptr().cast_mut(), bytes.len()) }?;
                let registered = self.bridge.host(
                    env,
                    M::RegisterFont,
                    0,
                    &[JValue::Object(&family), JValue::Object(&data)],
                );
                if registered.is_err() {
                    // Java may already hold a Font built over the buffer (registerFont
                    // can throw after Font.Builder(bytes).build()): never free it.
                    std::mem::forget(bytes.clone());
                }
                registered?;
                Ok(Box::new(bytes))
            })
        })
    }

    fn measure(
        &mut self,
        n: &Node,
        known: Size<Option<f32>>,
        available: Size<AvailableSpace>,
    ) -> Result<Size<f32>> {
        if n.kind == Kind::WebView {
            return Ok(Size {
                width: known.width.unwrap_or(0.),
                height: known.height.unwrap_or(0.),
            });
        }
        let substitute;
        let n = if matches!(n.kind, Kind::Picker | Kind::DatePicker) {
            substitute = controls::measure_node(n);
            &substitute
        } else {
            n
        };
        let image_key =
            (n.kind == Kind::Image).then_some(Arc::as_ptr(&n.image) as *const u8 as usize);
        if let Some((_, [width, height])) = image_key.and_then(|key| self.image_sizes.get(&key)) {
            return Ok(Size {
                width: known.width.unwrap_or(*width),
                height: known.height.unwrap_or(*height),
            });
        }
        let vm = VM.get().ok_or(Error::Tree("Android VM unavailable"))?;
        let mut env = vm.get_env().map_err(err)?;
        let bridge = self.bridge.clone();
        let values = env.with_local_frame(16, |env| -> Result<[f32; 2]> {
            context("measure", 0);
            let text = env.new_string(&*n.text)?;
            let width = known.width.unwrap_or(match available.width {
                AvailableSpace::Definite(v) => v.max(0.),
                AvailableSpace::MinContent => 0.,
                AvailableSpace::MaxContent => -1.,
            });
            // Only images read the encoded payload and only rich text reads runs;
            // skip copying them across JNI for every other measurement.
            let image = if n.kind == Kind::Image {
                JObject::from(env.byte_array_from_slice(&n.image)?)
            } else {
                JObject::null()
            };
            let family = env.new_string(&*n.typography.family)?;
            let runs = if n.kind == Kind::Text && !n.text_runs.is_empty() {
                JObject::from(env.byte_array_from_slice(&text_run_data(n))?)
            } else {
                JObject::null()
            };
            let axes = if n.font_axes.is_empty() {
                JObject::null()
            } else {
                JObject::from(env.new_string(font_axes(n))?)
            };
            let result = bridge
                .host(
                    env,
                    M::Measure,
                    0,
                    &[
                        JValue::Int(native_kind(n.kind)),
                        JValue::Object(&text),
                        JValue::Float(n.style.font_size),
                        JValue::Float(width),
                        JValue::Object(&image),
                        JValue::Object(&family),
                        JValue::Int(face_weight(n)),
                        JValue::Bool(n.typography.italic as u8),
                        JValue::Int(n.text_alignment() as i32),
                        JValue::Int(n.typography.max_lines),
                        JValue::Int(n.typography.overflow as i32),
                        JValue::Float(n.typography.letter_spacing),
                        JValue::Float(n.typography.line_height),
                        JValue::Int(n.typography.decoration as i32),
                        JValue::Object(&runs),
                        JValue::Object(&axes),
                        JValue::Int(n.text_input.keyboard as i32),
                        JValue::Int(n.text_input.action as i32),
                        JValue::Int(n.text_input.capitalization as i32),
                        JValue::Int(n.text_input.autofill as i32),
                        JValue::Int(n.text_input.flags as i32),
                        JValue::Bool(n.is_rtl() as u8),
                    ],
                )?
                .l()?;
            let mut values = [0f32; 2];
            env.get_float_array_region(JFloatArray::from(result), 0, &mut values)?;
            Ok(values)
        })?;
        if let Some(key) = image_key {
            if self.image_sizes.len() >= MAX_CACHED_IMAGE_SIZES {
                self.image_sizes.clear();
            }
            self.image_sizes.insert(key, (n.image.clone(), values));
        }
        Ok(Size {
            width: known.width.unwrap_or(values[0]),
            height: known.height.unwrap_or(values[1]),
        })
    }
}
