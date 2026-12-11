//! Android JNI adapter. GlobalRefs own native Views; no local JNI reference
//! escapes a call frame. All entry points are invoked by the Activity main thread.
//!
//! Hardening notes:
//! - Every JNI failure clears the pending Java exception and reports its class,
//!   message, the NativeHost method and the node id (logcat tag `DotNative`).
//! - Hot NativeHost methods are resolved once per session and invoked through
//!   cached `jmethodID`s; arguments are checked against the cached signature.
//! - One GlobalRef is held per live node. ART aborts the process when its global
//!   reference table (~51,200 entries) overflows, so the adapter refuses batches
//!   that would exceed `MAX_ANDROID_VIEWS` before any reference is created.
mod accessibility;
mod controls;
use crate::{AvailableSpace, Engine, Error, Kind, Measure, Node, Result, Size};
use jni::{
    objects::{GlobalRef, JClass, JFloatArray, JMethodID, JObject, JString, JValue, JValueOwned},
    signature::{Primitive, ReturnType},
    sys::{jfloat, jint, jvalue},
    JNIEnv, JavaVM,
};
use std::{
    cell::{Cell, RefCell},
    collections::{hash_map::Entry, HashMap, HashSet},
    rc::Rc,
    sync::{Arc, Mutex, OnceLock},
    thread::ThreadId,
};

/// Upper bound of live native node views (one GlobalRef each). ART's global
/// reference table holds ~51,200 entries for the whole process; the rest is left
/// for the runtime, plugins and platform views.
pub(crate) const MAX_ANDROID_VIEWS: usize = 40_000;

static VM: OnceLock<JavaVM> = OnceLock::new();
static MAIN_THREAD: OnceLock<ThreadId> = OnceLock::new();

// --- logcat ---------------------------------------------------------------
const LOG_WARN: i32 = 5;
const LOG_ERROR: i32 = 6;
#[link(name = "log")]
extern "C" {
    fn __android_log_write(
        priority: std::ffi::c_int,
        tag: *const std::ffi::c_char,
        text: *const std::ffi::c_char,
    ) -> std::ffi::c_int;
}
/// Writes to logcat (stderr is not captured for release apps).
pub(crate) fn log(priority: i32, message: &str) {
    let text = std::ffi::CString::new(message.replace('\0', "\u{fffd}")).unwrap_or_default();
    // SAFETY: both pointers are valid NUL-terminated strings for the call.
    unsafe { __android_log_write(priority, c"DotNative".as_ptr(), text.as_ptr()) };
}

// --- error reporting ---------------------------------------------------------
thread_local! {
    /// Last NativeHost operation and node id, attached to JNI error messages.
    static CONTEXT: Cell<(&'static str, u32)> = const { Cell::new(("JNI call", 0)) };
}
fn context(operation: &'static str, node: u32) {
    CONTEXT.with(|c| c.set((operation, node)));
}
/// `Error` carries `&'static str`. Detailed messages are interned (bounded) so the
/// managed side receives them through `dotnative_last_error` without leaking per call.
fn intern(message: String) -> &'static str {
    const LIMIT: usize = 64;
    static SEEN: Mutex<Vec<&'static str>> = Mutex::new(Vec::new());
    let mut seen = SEEN.lock().unwrap_or_else(|p| p.into_inner());
    if let Some(existing) = seen.iter().find(|s| **s == message) {
        return existing;
    }
    if seen.len() >= LIMIT {
        return "Android JNI call failed (details in logcat, tag DotNative)";
    }
    let leaked: &'static str = Box::leak(message.into_boxed_str());
    seen.push(leaked);
    leaked
}
/// Describes and clears the pending Java exception, returning `Throwable.toString()`.
/// Returning to Java or managed code with an exception pending would crash later
/// at an unrelated call site.
fn take_exception() -> Option<String> {
    let mut env = VM.get()?.get_env().ok()?;
    if !env.exception_check().unwrap_or(false) {
        return None;
    }
    let throwable = env.exception_occurred().ok()?;
    let _ = env.exception_describe();
    let _ = env.exception_clear();
    let described = env
        .call_method(&throwable, "toString", "()Ljava/lang/String;", &[])
        .and_then(|value| value.l())
        .map(JString::from);
    let text = match described {
        Ok(string) => {
            let text = env.get_string(&string).map(String::from);
            let _ = env.delete_local_ref(string);
            text.ok()
        }
        Err(_) => None,
    };
    if env.exception_check().unwrap_or(false) {
        let _ = env.exception_clear();
    }
    let _ = env.delete_local_ref(throwable);
    Some(text.unwrap_or_else(|| "Java exception (description unavailable)".into()))
}
fn err(error: jni::errors::Error) -> Error {
    let (operation, node) = CONTEXT.with(Cell::get);
    let cause = take_exception().unwrap_or_else(|| error.to_string());
    let message = if node != 0 {
        format!("Android {operation} failed for node {node}: {cause}")
    } else {
        format!("Android {operation} failed: {cause}")
    };
    log(LOG_ERROR, &message);
    Error::Measurement(intern(message))
}
// with_local_frame needs the JNI error conversion for frame allocation failures.
impl From<jni::errors::Error> for Error {
    fn from(e: jni::errors::Error) -> Self {
        err(e)
    }
}

// --- cached NativeHost methods --------------------------------------------
#[derive(Clone, Copy)]
enum Owner {
    /// `com.dotnative.runtime.NativeHost`
    Host,
    /// `android.view.View`
    View,
    /// Runtime class of the target (NativeHost$NodeView).
    Target,
}
#[derive(Clone, Copy)]
enum Ret {
    Void,
    Object,
    Array,
}
macro_rules! methods {
    ($($variant:ident => ($name:literal, $sig:literal, $ret:ident, $owner:ident)),* $(,)?) => {
        #[derive(Clone, Copy)]
        #[repr(usize)]
        enum M { $($variant),* }
        const METHODS: &[(&str, &str, Ret, Owner)] = &[$(($name, $sig, Ret::$ret, Owner::$owner)),*];
    };
}
methods! {
    RegisterFont => ("registerFont", "(Ljava/lang/String;Ljava/nio/ByteBuffer;)V", Void, Host),
    Measure => ("measure", "(ILjava/lang/String;FF[BLjava/lang/String;IZIIIFFI[BLjava/lang/String;IIIII)[F", Array, Host),
    Create => ("create", "(IIZ)Landroid/view/View;", Object, Host),
    Remove => ("remove", "(Landroid/view/View;)V", Void, Host),
    Configure => ("configure", "(Landroid/view/View;Ljava/lang/String;FFFFIFIF)V", Void, Host),
    Gradient => ("gradient", "(Landroid/view/View;[F[IIFFFF)V", Void, Host),
    Typography => ("typography", "(Landroid/view/View;Ljava/lang/String;IZIIIFFI)V", Void, Host),
    Projection => ("projection", "(Landroid/view/View;[F)V", Void, Host),
    Visual => ("visual", "(Landroid/view/View;[FIIZ)V", Void, Host),
    Control => ("control", "(Landroid/view/View;FFFIZLjava/lang/String;)V", Void, Host),
    TextInput => ("textInput", "(Landroid/view/View;IIIII)V", Void, Host),
    HintColor => ("hintColor", "(Landroid/view/View;I)V", Void, Host),
    Header => ("header", "(Landroid/view/View;Ljava/lang/String;ZZI[Ljava/lang/String;I)V", Void, Host),
    BottomNavigation => ("bottomNavigation", "(Landroid/view/View;I[Ljava/lang/String;[I)V", Void, Host),
    ScrollPosition => ("scrollPosition", "(Landroid/view/View;IFZ)V", Void, Host),
    ScrollPolicy => ("scrollPolicy", "(Landroid/view/View;ZI)V", Void, Host),
    BackgroundImage => ("backgroundImage", "(Landroid/view/View;[BI)V", Void, Host),
    Enabled => ("enabled", "(Landroid/view/View;Z)V", Void, Host),
    FontVariations => ("fontVariations", "(Landroid/view/View;Ljava/lang/String;)V", Void, Host),
    RichText => ("richText", "(Landroid/view/View;[B)V", Void, Host),
    Decoration => ("decoration", "(Landroid/view/View;[F[I[I)V", Void, Host),
    Image => ("image", "(Landroid/view/View;[B)V", Void, Host),
    ImageFit => ("imageFit", "(Landroid/view/View;I)V", Void, Host),
    ImageTint => ("imageTint", "(Landroid/view/View;ZI)V", Void, Host),
    Children => ("children", "(Landroid/view/View;[Landroid/view/View;)V", Void, Host),
    Chrome => ("chrome", "(I)V", Void, Host),
    Root => ("root", "(Landroid/view/View;)V", Void, Host),
    Frame => ("frame", "(Landroid/view/View;FFFF)V", Void, Host),
    VirtualList => ("virtualList", "(Landroid/view/View;[Landroid/view/View;[F)V", Void, Host),
    Navigation => ("navigation", "(Landroid/view/View;[Landroid/view/View;IIFI)V", Void, Host),
    SetVisibility => ("setVisibility", "(I)V", Void, View),
    BringToFront => ("bringToFront", "()V", Void, View),
    DetachPlatformView => ("detachPlatformView", "()V", Void, Target),
    MountPlatformView => ("mountPlatformView", "(ILjava/lang/String;)V", Void, Target),
    Modal => ("modal", "(Landroid/view/View;II[F[II)V", Void, Host),
    BackInterception => ("backInterception", "(Landroid/view/View;Z)V", Void, Host),
    Gestures => ("gestures", "(Landroid/view/View;IIFIII)V", Void, Host),
    RefreshControl => ("refreshControl", "(Landroid/view/View;ZZ)V", Void, Host),
    SwipeActions => ("swipeActions", "(Landroid/view/View;[Ljava/lang/String;[I[I[II)V", Void, Host),
    Picker => ("picker", "(Landroid/view/View;IILjava/lang/String;[Ljava/lang/String;)V", Void, Host),
    DatePicker => ("datePicker", "(Landroid/view/View;IIJZJZJ)V", Void, Host),
    WebSource => ("webSource", "(Landroid/view/View;ILjava/lang/String;Ljava/lang/String;)V", Void, Host),
    WebPolicy => ("webPolicy", "(Landroid/view/View;Z)V", Void, Host),
    WebBridge => ("webBridge", "(Landroid/view/View;Ljava/lang/String;)V", Void, Host),
    WebEvaluate => ("webEvaluate", "(Landroid/view/View;ILjava/lang/String;)V", Void, Host),
    WebCommand => ("webCommand", "(Landroid/view/View;ILjava/lang/String;)V", Void, Host),
    ShowDialog => ("presentDialog", "(IIZZLjava/lang/String;Ljava/lang/String;Ljava/lang/String;Ljava/lang/String;[I[Ljava/lang/String;)V", Void, Host),
    DismissDialog => ("closeDialog", "(I)V", Void, Host),
    ReleaseNode => ("releaseNode", "(Landroid/view/View;)V", Void, Host),
    Direction => ("direction", "(Landroid/view/View;Z)V", Void, Host),
    Semantics => ("semantics", "(Landroid/view/View;IIIIIILjava/lang/String;Ljava/lang/String;Ljava/lang/String;I[Ljava/lang/String;[Landroid/view/View;Z)V", Void, Host),
    AccessibilityOrder => ("accessibilityOrder", "([Landroid/view/View;Z)V", Void, Host),
    Announce => ("announce", "(Landroid/view/View;Ljava/lang/String;Z)V", Void, Host),
    AccessibilityFocus => ("accessibilityFocus", "(Landroid/view/View;)V", Void, Host),
}
const MAX_ARGS: usize = 24;
/// JNI parameter type codes of a method descriptor: one byte per parameter,
/// `L` for any reference (objects and arrays).
fn parameter_codes(signature: &str) -> Option<Vec<u8>> {
    let bytes = signature.as_bytes();
    let end = signature.find(')')?;
    let mut codes = Vec::new();
    let mut index = 1;
    while index < end {
        match bytes[index] {
            b'[' => {
                while bytes.get(index) == Some(&b'[') {
                    index += 1;
                }
                if bytes.get(index) == Some(&b'L') {
                    index += signature[index..].find(';')?;
                }
                codes.push(b'L');
            }
            b'L' => {
                index += signature[index..].find(';')?;
                codes.push(b'L');
            }
            code => codes.push(code),
        }
        index += 1;
    }
    Some(codes)
}
fn argument_code(value: &JValue) -> u8 {
    match value {
        JValue::Object(_) => b'L',
        JValue::Byte(_) => b'B',
        JValue::Char(_) => b'C',
        JValue::Short(_) => b'S',
        JValue::Int(_) => b'I',
        JValue::Long(_) => b'J',
        JValue::Bool(_) => b'Z',
        JValue::Float(_) => b'F',
        JValue::Double(_) => b'D',
        JValue::Void => b'V',
    }
}
struct Resolved {
    id: JMethodID,
    parameters: Box<[u8]>,
}
/// Session-scoped JNI handles shared by the measurer and the view registry.
struct Bridge {
    host: GlobalRef,
    host_class: GlobalRef,
    view_class: GlobalRef,
    /// `NativeHost$NodeView`, the only class `NativeHost.create` may return.
    node_view_class: GlobalRef,
    string_class: GlobalRef,
    methods: RefCell<Vec<Option<Rc<Resolved>>>>,
}
impl Bridge {
    fn new(env: &mut JNIEnv, host: &JObject) -> Result<Self> {
        context("NativeHost bridge setup", 0);
        let host_class = env.get_object_class(host)?;
        let view_class = env.find_class("android/view/View")?;
        let string_class = env.find_class("java/lang/String")?;
        // `FindClass` from a native method uses the class loader of the Java method
        // that called it. `start` is a native method of NativeHost, so NativeHost's own
        // loader resolves its private nested NodeView class (a lookup through the
        // first created view's runtime class would trust an overridable factory).
        let node_view_class = env.find_class("com/dotnative/runtime/NativeHost$NodeView")?;
        Ok(Self {
            host: env.new_global_ref(host)?,
            host_class: env.new_global_ref(host_class)?,
            view_class: env.new_global_ref(view_class)?,
            node_view_class: env.new_global_ref(node_view_class)?,
            string_class: env.new_global_ref(string_class)?,
            methods: RefCell::new(vec![None; METHODS.len()]),
        })
    }
    fn view_class(&self) -> &JClass<'static> {
        self.view_class.as_obj().into()
    }
    fn node_view_class(&self) -> &JClass<'static> {
        self.node_view_class.as_obj().into()
    }
    fn string_class(&self) -> &JClass<'static> {
        self.string_class.as_obj().into()
    }
    fn resolve(&self, env: &mut JNIEnv, method: M) -> Result<Rc<Resolved>> {
        if let Some(resolved) = &self.methods.borrow()[method as usize] {
            return Ok(resolved.clone());
        }
        let (name, signature, _, owner) = METHODS[method as usize];
        let id = match owner {
            Owner::Host => {
                let class: &JClass = self.host_class.as_obj().into();
                env.get_method_id(class, name, signature)?
            }
            Owner::View => env.get_method_id(self.view_class(), name, signature)?,
            // Resolved against NodeView itself; every target is verified to be an
            // instance of it when the view is created (see `Registry::sync`).
            Owner::Target => env.get_method_id(self.node_view_class(), name, signature)?,
        };
        let parameters = parameter_codes(signature)
            .ok_or(Error::Tree("invalid cached JNI signature"))?
            .into_boxed_slice();
        let resolved = Rc::new(Resolved { id, parameters });
        self.methods.borrow_mut()[method as usize] = Some(resolved.clone());
        Ok(resolved)
    }
    fn call<'local>(
        &self,
        env: &mut JNIEnv<'local>,
        target: &JObject,
        method: M,
        node: u32,
        args: &[JValue],
    ) -> Result<JValueOwned<'local>> {
        let (name, _, ret, _) = METHODS[method as usize];
        context(name, node);
        let resolved = self.resolve(env, method)?;
        if args.len() > MAX_ARGS
            || resolved.parameters.len() != args.len()
            || resolved
                .parameters
                .iter()
                .zip(args)
                .any(|(code, arg)| *code != argument_code(arg))
        {
            log(
                LOG_ERROR,
                &format!("JNI argument mismatch for NativeHost.{name}"),
            );
            return Err(Error::Tree("JNI argument mismatch for cached method"));
        }
        let mut raw = [jvalue { j: 0 }; MAX_ARGS];
        for (slot, arg) in raw.iter_mut().zip(args) {
            *slot = arg.as_jni();
        }
        let ret = match ret {
            Ret::Void => ReturnType::Primitive(Primitive::Void),
            Ret::Object => ReturnType::Object,
            Ret::Array => ReturnType::Array,
        };
        // SAFETY: the method ID was resolved from METHODS (for Owner::Target against
        // NodeView, whose instances are the only targets: checked after M::Create) and
        // the argument kinds were checked against that signature above.
        unsafe { env.call_method_unchecked(target, resolved.id, ret, &raw[..args.len()]) }
            .map_err(err)
    }
    fn host<'local>(
        &self,
        env: &mut JNIEnv<'local>,
        method: M,
        node: u32,
        args: &[JValue],
    ) -> Result<JValueOwned<'local>> {
        self.call(env, self.host.as_obj(), method, node, args)
    }
}

struct NativeMeasurer {
    bridge: Rc<Bridge>,
    /// Encoded image intrinsic sizes keyed by payload identity. The Arc keeps the
    /// key address alive, so a reused allocation can never alias a stale entry.
    image_sizes: HashMap<usize, (Arc<[u8]>, [f32; 2])>,
}
const MAX_CACHED_IMAGE_SIZES: usize = 512;
fn font_axes(node: &Node) -> String {
    node.font_axes
        .iter()
        .map(|(tag, value)| format!("'{}' {value}", std::str::from_utf8(tag).unwrap()))
        .collect::<Vec<_>>()
        .join(",")
}
fn text_run_data(n: &Node) -> Vec<u8> {
    let mut bytes = (n.text_runs.len() as u32).to_le_bytes().to_vec();
    for run in n.text_runs.iter() {
        let styled = n.run_style(run);
        bytes.extend((run.text.encode_utf16().count() as u32).to_le_bytes());
        bytes.extend(styled.style.font_size.to_le_bytes());
        bytes.extend(color(styled.style.foreground).to_le_bytes());
        bytes.extend((styled.typography.weight as i32).to_le_bytes());
        bytes.push(styled.typography.italic as u8);
        bytes.push(styled.typography.decoration);
        bytes.extend((styled.typography.family.len() as u32).to_le_bytes());
        bytes.extend(styled.typography.family.as_bytes());
    }
    bytes
}
impl Measure for NativeMeasurer {
    fn validate_style(&self, node: &Node) -> Result<()> {
        if node.kind == Kind::DesktopNavigation {
            return Err(Error::Tree(
                "native desktop navigation requires macOS or Windows",
            ));
        }
        crate::font_assets::ensure(node, |asset| {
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
struct Registry {
    bridge: Rc<Bridge>,
    views: HashMap<u32, GlobalRef>,
    mounted: HashMap<u32, String>,
    applied: im::HashMap<u32, std::sync::Arc<Node>>,
    window_background: [u8; 4],
    frames: HashMap<u32, crate::engine::Frame>,
    root: u32,
}
// Keep the Java ABI explicit; Rust enum discriminants are not wire IDs.
/// A node that carries a font asset is drawn with exactly that face (iOS selects it by its PostScript
/// name and ignores the requested weight); a family registered with several weights must not pick
/// another one on Android just because the style asks for a bolder weight.
fn face_weight(n: &Node) -> i32 {
    n.font_asset
        .as_ref()
        .map_or(n.typography.weight as i32, |asset| asset.weight as i32)
}

fn native_kind(kind: Kind) -> i32 {
    kind.wire_id()
}

fn color(v: [u8; 4]) -> i32 {
    u32::from_be_bytes([v[3], v[0], v[1], v[2]]) as i32
}
/// Number of nodes in the committed subtree rooted at `id` (0 if absent).
fn subtree_size(e: &Engine, id: u32) -> usize {
    let mut stack = vec![id];
    let mut count = 0;
    while let Some(id) = stack.pop() {
        if let Some(node) = e.node(id) {
            count += 1;
            stack.extend(node.children.iter().copied());
        }
    }
    count
}
/// Rejects, before commit, a batch whose created nodes would push live native views
/// past `MAX_ANDROID_VIEWS`. Only parses the batch when it could possibly matter.
fn check_view_budget(e: &Engine, bytes: &[u8]) -> Result<()> {
    // Smallest legal command record is 9 bytes after the 16-byte header.
    let max_creates = bytes.len().saturating_sub(16) / 9;
    if e.node_count() + max_creates <= MAX_ANDROID_VIEWS {
        return Ok(());
    }
    let mut projected = e.node_count();
    for command in crate::protocol::parse(bytes)? {
        match command {
            crate::protocol::Command::Create(..) => projected += 1,
            crate::protocol::Command::Delete(id) => {
                projected = projected.saturating_sub(subtree_size(e, id))
            }
            _ => {}
        }
    }
    if projected > MAX_ANDROID_VIEWS {
        log(
            LOG_ERROR,
            &format!(
                "batch rejected: {projected} native views would exceed the Android limit of {MAX_ANDROID_VIEWS} (ART global reference table); virtualize long lists"
            ),
        );
        return Err(Error::Tree(
            "Android native view limit (40000) exceeded; virtualize long lists",
        ));
    }
    Ok(())
}
impl Registry {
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
    fn sync(&mut self, e: &Engine) -> Result<()> {
        let frames: Vec<_> = e
            .nodes()
            .map(|(id, _)| e.frame(id).map(|f| (id, f)))
            .collect::<Result<_>>()?;
        let virtual_documents: HashSet<u32> = e
            .nodes()
            .filter(|(_, n)| n.virtual_list)
            .map(|(_, n)| n.children[0])
            .collect();
        let virtual_parents: HashSet<u32> = e
            .nodes()
            .filter(|(_, n)| n.virtual_list)
            .map(|(id, _)| id)
            .chain(virtual_documents.iter().copied())
            .collect();
        let mut rebound = HashSet::new();
        for (old, new) in super::row_recycling::plan(&self.applied, e) {
            if let Some(view) = self.views.remove(&old) {
                self.views.insert(new, view);
                if let Some(name) = self.mounted.remove(&old) {
                    self.mounted.insert(new, name);
                    rebound.insert(new);
                }
                crate::events::rebind(old, new);
                controls::rebind(old, new);
            }
        }
        crate::events::retain_bindings(|id| e.node(id).is_some());
        let b = self.bridge.clone();
        let vm = VM.get().ok_or(Error::Tree("Android VM unavailable"))?;
        context("sync", 0);
        let mut env = vm.get_env()?;
        let deleted: Vec<_> = self
            .views
            .keys()
            .filter(|id| e.node(**id).is_none())
            .copied()
            .collect();
        for id in deleted {
            self.frames.remove(&id);
            self.mounted.remove(&id);
            let v = self.views.remove(&id).unwrap();
            // `v` is dropped at the end of this iteration (DeleteGlobalRef), even if
            // Java throws: deleted nodes never keep their reference until stop.
            b.call(&mut env, v.as_obj(), M::DetachPlatformView, id, &[])?;
            if matches!(
                self.applied.get(&id).map(|n| n.kind),
                Some(Kind::WebView | Kind::DatePicker | Kind::Picker)
            ) {
                b.host(&mut env, M::ReleaseNode, id, &[JValue::Object(v.as_obj())])?;
            }
            b.host(&mut env, M::Remove, id, &[JValue::Object(v.as_obj())])?;
        }
        // Hard guard for anything the pre-commit estimate missed: never create the
        // GlobalRef that would push the process towards ART's table overflow abort.
        let creating = e
            .nodes()
            .filter(|(id, _)| !self.views.contains_key(id))
            .count();
        if self.views.len() + creating > MAX_ANDROID_VIEWS {
            log(
                LOG_ERROR,
                &format!(
                    "refusing to create {creating} native views ({} live): Android limit is {MAX_ANDROID_VIEWS}",
                    self.views.len()
                ),
            );
            return Err(Error::Tree(
                "Android native view limit (40000) exceeded; virtualize long lists",
            ));
        }
        for (id, n) in e.nodes() {
            let mount = n.kind == Kind::PlatformView
                && (self.mounted.get(&id).map(String::as_str) != Some(n.platform_view.as_ref())
                    || rebound.contains(&id));
            env.with_local_frame(16, |env| -> Result<()> {
                context("sync", id);
                if let Entry::Vacant(slot) = self.views.entry(id) {
                    let v = b
                        .host(
                            env,
                            M::Create,
                            id,
                            &[
                                JValue::Int(id as i32),
                                JValue::Int(native_kind(n.kind)),
                                JValue::Bool(n.virtual_list as u8),
                            ],
                        )?
                        .l()?;
                    // Owner::Target method IDs are resolved against NodeView and called
                    // unchecked: refuse anything else (create is final, this is the guard).
                    if !env.is_instance_of(&v, b.node_view_class())? {
                        return Err(Error::Tree("NativeHost.create must return a NodeView"));
                    }
                    slot.insert(env.new_global_ref(v)?);
                }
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
                if self.applied.get(&id).is_none_or(|old| {
                    !std::ptr::eq(&**old, n) && (old.resolved_flow != n.resolved_flow)
                }) {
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
                    && self.applied.get(&id).is_none_or(|old| {
                        !std::ptr::eq(&**old, n) && (old.text_input != n.text_input)
                    })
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
                        !std::ptr::eq(&**old, n)
                            && (old.text_input != n.text_input || old.style != n.style)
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
                            && ({
                                old.header != n.header || old.text != n.text || old.style != n.style
                            })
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
                                old.contain_scroll != n.contain_scroll
                                    || old.scroll_axis != n.scroll_axis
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
                if self.applied.get(&id).is_none_or(|old| {
                    !std::ptr::eq(&**old, n)
                        && ({
                            old.background_image != n.background_image
                                || old.background_fit != n.background_fit
                        })
                }) && (n.kind.is_container())
                {
                    let bytes = env.byte_array_from_slice(&n.background_image)?;
                    b.host(
                        env,
                        M::BackgroundImage,
                        id,
                        &[
                            JValue::Object(self.views[&id].as_obj()),
                            JValue::Object(&bytes),
                            JValue::Int(n.background_fit as i32),
                        ],
                    )?;
                }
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
                    let bytes = env.byte_array_from_slice(&n.image)?;
                    b.host(
                        env,
                        M::Image,
                        id,
                        &[
                            JValue::Object(self.views[&id].as_obj()),
                            JValue::Object(&bytes),
                        ],
                    )?;
                }
                if mount {
                    let name = env.new_string(&*n.platform_view)?;
                    b.call(
                        env,
                        self.views[&id].as_obj(),
                        M::MountPlatformView,
                        id,
                        &[JValue::Int(id as i32), JValue::Object(&name)],
                    )?;
                }
                Ok(())
            })?;
            if mount {
                self.mounted.insert(id, n.platform_view.to_string());
            }
        }
        for (id, node) in e.nodes() {
            if node.kind == Kind::Image
                && self.applied.get(&id).is_none_or(|old| {
                    !std::ptr::eq(&**old, node) && (old.image_fit != node.image_fit)
                })
            {
                b.host(
                    &mut env,
                    M::ImageFit,
                    id,
                    &[
                        JValue::Object(self.views[&id].as_obj()),
                        JValue::Int(node.image_fit as i32),
                    ],
                )?;
            }
        }
        for (id, node) in e.nodes() {
            if node.kind == Kind::Image
                && self.applied.get(&id).is_none_or(|old| {
                    !std::ptr::eq(&**old, node) && (old.image_tint != node.image_tint)
                })
            {
                let color = node.image_tint.unwrap_or([0; 4]);
                b.host(
                    &mut env,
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
        for (id, node) in e.nodes() {
            if virtual_parents.contains(&id) || !node.kind.is_container() {
                continue;
            }
            if self
                .applied
                .get(&id)
                .is_none_or(|old| !std::ptr::eq(&**old, node) && (old.children != node.children))
            {
                env.with_local_frame(8, |env| -> Result<()> {
                    let children = env.new_object_array(
                        node.children.len() as i32,
                        b.view_class(),
                        JObject::null(),
                    )?;
                    for (index, child) in node.children.iter().enumerate() {
                        env.set_object_array_element(
                            &children,
                            index as i32,
                            self.views[child].as_obj(),
                        )?;
                    }
                    b.host(
                        env,
                        M::Children,
                        id,
                        &[
                            JValue::Object(self.views[&id].as_obj()),
                            JValue::Object(&children),
                        ],
                    )?;
                    Ok(())
                })?;
            }
        }
        for (id, node) in e.nodes() {
            if virtual_parents.contains(&id) {
                continue;
            }
            if self.applied.get(&id).is_none_or(|old| {
                !std::ptr::eq(&**old, node)
                    && ({
                        old.paint_children != node.paint_children || old.children != node.children
                    })
            }) {
                for child in &node.paint_children {
                    b.call(
                        &mut env,
                        self.views[child].as_obj(),
                        M::BringToFront,
                        *child,
                        &[],
                    )?;
                }
            }
        }
        if e.node(e.root()).is_some() {
            let background = e.window_background();
            if self.root != e.root() || self.window_background != background {
                // Transparent content leaves the runner's initial OS surface intact.
                // NavigationHost provides the effective application's opaque palette.
                if background[3] == 255 {
                    b.host(
                        &mut env,
                        M::Chrome,
                        e.root(),
                        &[JValue::Int(color(background))],
                    )?;
                }
                self.window_background = background;
            }
        }
        if self.root != e.root() {
            let null = JObject::null();
            let root = self
                .views
                .get(&e.root())
                .map(|v| v.as_obj())
                .unwrap_or(&null);
            b.host(&mut env, M::Root, e.root(), &[JValue::Object(root)])?;
        }
        for (id, f) in frames {
            if self.frames.get(&id) == Some(&f) {
                continue;
            }
            b.host(
                &mut env,
                M::Frame,
                id,
                &[
                    JValue::Object(self.views[&id].as_obj()),
                    JValue::Float(f.x),
                    JValue::Float(f.y),
                    JValue::Float(f.width),
                    JValue::Float(f.height),
                ],
            )?;
            self.frames.insert(id, f);
        }
        for (id, node) in e.nodes().filter(|(_, n)| n.virtual_list) {
            let document = e
                .node(node.children[0])
                .expect("validated virtual document");
            env.with_local_frame(8, |env| -> Result<()> {
                let rows = env.new_object_array(
                    document.children.len() as i32,
                    b.view_class(),
                    JObject::null(),
                )?;
                let mut positions = Vec::with_capacity(document.children.len() + 1);
                for (index, child) in document.children.iter().enumerate() {
                    env.set_object_array_element(&rows, index as i32, self.views[child].as_obj())?;
                    positions.push(e.frame(*child)?.y);
                }
                positions.push(e.frame(node.children[0])?.height);
                let offsets = env.new_float_array(positions.len() as i32)?;
                env.set_float_array_region(&offsets, 0, &positions)?;
                b.host(
                    env,
                    M::VirtualList,
                    id,
                    &[
                        JValue::Object(self.views[&id].as_obj()),
                        JValue::Object(&rows),
                        JValue::Object(&offsets),
                    ],
                )?;
                Ok(())
            })?;
        }
        for (id, node) in e.nodes().filter(|(_, n)| n.kind == Kind::Navigation) {
            env.with_local_frame(8, |env| -> Result<()> {
                let pages = env.new_object_array(
                    node.children.len() as i32,
                    b.view_class(),
                    JObject::null(),
                )?;
                for (index, child) in node.children.iter().enumerate() {
                    env.set_object_array_element(&pages, index as i32, self.views[child].as_obj())?;
                }
                b.host(
                    env,
                    M::Navigation,
                    id,
                    &[
                        JValue::Object(self.views[&id].as_obj()),
                        JValue::Object(&pages),
                        JValue::Int(node.control.value as i32),
                        JValue::Int(node.navigation_transition as i32),
                        JValue::Float(node.navigation_duration),
                        JValue::Int(node.navigation_easing as i32),
                    ],
                )?;
                Ok(())
            })?;
        }
        for (id, node) in e.nodes().filter(|(_, n)| n.kind == Kind::Navigation) {
            if self.applied.get(&id).is_none_or(|old| {
                !std::ptr::eq(&**old, node) && (old.back_intercept != node.back_intercept)
            }) {
                b.host(
                    &mut env,
                    M::BackInterception,
                    id,
                    &[
                        JValue::Object(self.views[&id].as_obj()),
                        JValue::Bool(node.back_intercept as u8),
                    ],
                )?;
            }
        }
        // After children and frames: the host is presented in NativeHost's overlay.
        for (id, node) in e.nodes().filter(|(_, n)| n.kind == Kind::ModalHost) {
            if self
                .applied
                .get(&id)
                .is_some_and(|old| old.kind == Kind::ModalHost && old.modal == node.modal)
            {
                continue;
            }
            env.with_local_frame(8, |env| -> Result<()> {
                let count = node.modal.detents.len() as i32;
                let heights = env.new_float_array(count)?;
                let kinds = env.new_int_array(count)?;
                let values: Vec<f32> = node.modal.detents.iter().map(|d| d.1).collect();
                let codes: Vec<i32> = node.modal.detents.iter().map(|d| d.0 as i32).collect();
                env.set_float_array_region(&heights, 0, &values)?;
                env.set_int_array_region(&kinds, 0, &codes)?;
                b.host(
                    env,
                    M::Modal,
                    id,
                    &[
                        JValue::Object(self.views[&id].as_obj()),
                        JValue::Int(node.modal.style as i32),
                        JValue::Int(node.modal.flags as i32),
                        JValue::Object(&heights),
                        JValue::Object(&kinds),
                        JValue::Int(node.modal.selected as i32),
                    ],
                )?;
                Ok(())
            })?;
        }
        self.sync_native_controls(&mut env, e)?;
        self.root = e.root();
        self.applied = e.presentation_nodes();
        Ok(())
    }
}
thread_local! {static REGISTRY:RefCell<Option<Registry>>=const{RefCell::new(None)};}
pub(crate) fn flush(bytes: &[u8]) -> Result<()> {
    REGISTRY.with(|r| {
        let mut r = r
            .try_borrow_mut()
            .map_err(|_| Error::Tree("reentrant Android sync"))?;
        let r = r
            .as_mut()
            .ok_or(Error::Tree("initialize Android before flush"))?;
        crate::ENGINE.with(|e| {
            let mut e = e
                .try_borrow_mut()
                .map_err(|_| Error::Tree("reentrant engine"))?;
            let e = e.as_mut().ok_or(Error::Tree("missing engine"))?;
            check_view_budget(e, bytes)?;
            e.flush(bytes)?;
            e.report_layouts()?;
            let plan = accessibility::plan(r, e);
            r.sync(e)?;
            accessibility::apply(r, e, plan)?;
            let actions = e.take_actions();
            if actions.is_empty() {
                return Ok(());
            }
            let vm = VM.get().ok_or(Error::Tree("Android VM unavailable"))?;
            let mut env = vm.get_env()?;
            r.run_actions(&mut env, actions)
        })
    })
}
extern "C" {
    fn dotnative_app_start(w: f32, h: f32) -> i32;
    fn dotnative_app_resize(w: f32, h: f32) -> i32;
    fn dotnative_app_insets(top: f32, bottom: f32, keyboard: f32) -> i32;
    fn dotnative_app_tick() -> i32;
    fn dotnative_app_stop() -> i32;
    fn dotnative_app_activity(activity: i32) -> i32;
    fn dotnative_app_system_theme(theme: i32) -> i32;
    fn dotnative_app_accessibility(motion: i32, scale: f32, contrast: i32) -> i32;
}
/// Native events feed the owner thread's queue, which only the main thread polls.
/// NativeHost marshals off-main callbacks; anything else is a runner bug, so it is
/// logged loudly instead of vanishing into another thread's queue.
fn on_main_thread(entry: &str) -> bool {
    match MAIN_THREAD.get() {
        Some(main) if *main == std::thread::current().id() => true,
        Some(_) => {
            log(
                LOG_ERROR,
                &format!("NativeHost.{entry} called off the main thread; event dropped. Post it to the main Looper."),
            );
            false
        }
        None => {
            log(
                LOG_WARN,
                &format!("NativeHost.{entry} called before start; event dropped"),
            );
            false
        }
    }
}
// extern C never permits unwinding. Release builds also use panic=abort.
#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_start(
    mut env: JNIEnv,
    _class: JClass,
    host: JObject,
    w: jfloat,
    h: jfloat,
) -> jint {
    let result = (|| -> Result<()> {
        context("start", 0);
        let current = env
            .call_static_method(
                "android/os/Looper",
                "myLooper",
                "()Landroid/os/Looper;",
                &[],
            )?
            .l()?;
        let main = env
            .call_static_method(
                "android/os/Looper",
                "getMainLooper",
                "()Landroid/os/Looper;",
                &[],
            )?
            .l()?;
        if !env.is_same_object(current, main)? {
            return Err(Error::Tree("Android requires main looper"));
        }
        if VM.get().is_none() {
            let _ = VM.set(env.get_java_vm()?);
        }
        let _ = MAIN_THREAD.set(std::thread::current().id());
        // Packaged assets are read natively; a failure only means managed code finds none.
        if let Err(error) = crate::app_assets::init(&mut env, &host) {
            let _ = take_exception();
            log(
                LOG_WARN,
                &format!("application assets unavailable: {error}"),
            );
        }
        let bridge = Rc::new(Bridge::new(&mut env, &host)?);
        // Activity recreation is allowed only after stop has released the old session.
        crate::initialize(Box::new(NativeMeasurer {
            bridge: bridge.clone(),
            image_sizes: HashMap::new(),
        }))?;
        REGISTRY.with(|r| {
            *r.borrow_mut() = Some(Registry {
                bridge,
                views: HashMap::new(),
                mounted: HashMap::new(),
                applied: im::HashMap::new(),
                window_background: [0; 4],
                frames: HashMap::new(),
                root: 0,
            })
        });
        Ok(())
    })();
    match result {
        // Android can lay out the replacement Activity before the previous
        // Activity's onDestroy releases the process-wide native session.
        Err(Error::Tree("session already initialized")) => return 1,
        Err(error) => {
            let _ = take_exception();
            log(LOG_ERROR, &format!("start failed: {error}"));
            return -1;
        }
        Ok(()) => {}
    }
    // SAFETY: scalar-only call into the host runtime's exported entry point (no pointers);
    // JNI calls this on the Activity's main thread, the thread the runtime is bound to.
    unsafe { dotnative_app_start(w, h) }
}
#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_resize(
    _env: JNIEnv,
    _class: JClass,
    w: jfloat,
    h: jfloat,
) -> jint {
    // SAFETY: scalar-only call into the host runtime's exported entry point (no pointers);
    // JNI calls this on the Activity's main thread, the thread the runtime is bound to.
    unsafe { dotnative_app_resize(w, h) }
}
#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_windowInsets(
    _env: JNIEnv,
    _class: JClass,
    top: jfloat,
    bottom: jfloat,
    keyboard: jfloat,
) -> jint {
    // SAFETY: scalar-only call into the host runtime's exported entry point (no pointers);
    // JNI calls this on the Activity's main thread, the thread the runtime is bound to.
    unsafe { dotnative_app_insets(top, bottom, keyboard) }
}
#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_tick(
    _env: JNIEnv,
    _class: JClass,
) -> jint {
    // SAFETY: scalar-only call into the host runtime's exported entry point (no pointers);
    // JNI calls this on the Activity's main thread, the thread the runtime is bound to.
    unsafe { dotnative_app_tick() }
}
#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_click(
    _env: JNIEnv,
    _class: JClass,
    id: jint,
) {
    if on_main_thread("click") {
        crate::events::enqueue(id as u32);
    }
}
#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_stop(
    _env: JNIEnv,
    _class: JClass,
) -> jint {
    // A stop that arrives while a flush (or another registry use) is on the stack
    // must not panic on a RefCell borrow. Status 1 makes NativeHost.pollStop retry
    // in 10 ms (the same status a not-yet-released session uses), so it is the
    // right answer here; any other nonzero status would reach check() and crash.
    // Checked before the managed stop so the session is not half torn down.
    let busy = REGISTRY.with(|r| r.try_borrow_mut().is_err())
        || crate::ENGINE.with(|e| e.try_borrow_mut().is_err());
    if busy {
        log(
            LOG_ERROR,
            "stop deferred: the registry or engine is borrowed by a flush in progress",
        );
        return 1;
    }
    // SAFETY: FFI call with no arguments; the managed host owns its own state.
    let result = unsafe { dotnative_app_stop() };
    if result == 0 {
        crate::plugins::detach();
        PLUGIN_BRIDGE.with(|slot| slot.borrow_mut().take());
        crate::events::clear();
        controls::reset();
        crate::locale::reset();
        // Dropping the registry and the engine's measurer releases every view
        // GlobalRef and the cached class references of this session.
        // Both were verified free above and nothing in between can borrow them;
        // if that ever changes, report a retry instead of panicking.
        let released = REGISTRY.with(|r| r.try_borrow_mut().map(|mut r| r.take()).is_ok())
            && crate::ENGINE.with(|e| e.try_borrow_mut().map(|mut e| e.take()).is_ok());
        if !released {
            log(LOG_ERROR, "stop could not release the session: borrowed");
            return 1;
        }
    } else if result < 0 {
        log(LOG_ERROR, &format!("stop failed with status {result}"));
    }
    result
}

#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_event(
    mut env: JNIEnv,
    _class: JClass,
    id: jint,
    kind: jint,
    value: jfloat,
    text: jni::objects::JString,
) {
    if !on_main_thread("event") {
        return;
    }
    let text: String = if text.is_null() {
        String::new()
    } else {
        match env.get_string(&text) {
            Ok(s) => s.into(),
            Err(error) => {
                context("event", id as u32);
                let _ = err(error);
                return;
            }
        }
    };
    crate::events::emit(id as u32, kind as u32, value, text);
}

/// Locale report: newline-separated BCP-47 tags (formatting locale first,
/// then preferred languages) and the configuration layout direction (1/2).
#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_locale(
    mut env: JNIEnv,
    _class: JClass,
    tags: jni::objects::JString,
    direction: jint,
) -> jint {
    // NativeHost.startWhenReady calls syncLocale() before start(), when MAIN_THREAD is
    // not recorded yet and the first report must still be stored. Only reject a call
    // from a thread other than the recorded main thread.
    if MAIN_THREAD
        .get()
        .is_some_and(|main| *main != std::thread::current().id())
    {
        log(
            LOG_ERROR,
            "NativeHost.locale called off the main thread; report dropped",
        );
        return -1;
    }
    let tags: String = match env.get_string(&tags) {
        Ok(s) => s.into(),
        Err(_) => return -1,
    };
    let mut lines = tags.lines();
    let locale = lines.next().unwrap_or_default();
    if !(1..=2).contains(&direction) || crate::locale::normalize(locale).is_none() {
        return -1;
    }
    crate::locale::publish(locale, lines, Some(direction == 2));
    0
}

#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_activity(
    _env: JNIEnv,
    _class: JClass,
    activity: jint,
) -> jint {
    // SAFETY: scalar-only call into the host runtime's exported entry point (no pointers);
    // JNI calls this on the Activity's main thread, the thread the runtime is bound to.
    unsafe { dotnative_app_activity(activity) }
}

#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_systemTheme(
    _env: JNIEnv,
    _class: JClass,
    theme: jint,
) -> jint {
    // SAFETY: scalar-only call into the host runtime's exported entry point (no pointers);
    // JNI calls this on the Activity's main thread, the thread the runtime is bound to.
    unsafe { dotnative_app_system_theme(theme) }
}

// One JNI bridge for all plugins. Native SDKs copy borrowed request bytes before
// returning; no per-plugin JNI functions are required.
thread_local! {
    static PLUGIN_BRIDGE: RefCell<Option<(Arc<JavaVM>, GlobalRef)>> = const { RefCell::new(None) };
}
// SAFETY (caller contract): the plugin runtime passes `bytes` valid for `len` bytes for
// the duration of the call and invokes this on the thread that registered the channel.
unsafe extern "C" fn dispatch_plugin(bytes: *const u8, len: usize) {
    let bridge = PLUGIN_BRIDGE.with(|slot| slot.borrow().clone());
    if let Some((vm, class)) = bridge {
        if let Ok(mut env) = vm.attach_current_thread() {
            let result = env.with_local_frame(8, |env| -> jni::errors::Result<()> {
                let data =
                    // SAFETY: the plugin runtime guarantees `bytes` points to `len` readable bytes for the
                    // duration of this callback; the slice is copied into a Java array before returning.
                    env.byte_array_from_slice(unsafe { std::slice::from_raw_parts(bytes, len) })?;
                let class: &JClass = class.as_obj().into();
                env.call_static_method(class, "dispatch", "([B)V", &[JValue::Object(&data)])?;
                Ok(())
            });
            if let Err(error) = result {
                let cause = take_exception().unwrap_or_else(|| error.to_string());
                log(LOG_ERROR, &format!("plugin dispatch failed: {cause}"));
                let _ = env.exception_clear();
            }
        }
    }
}
#[no_mangle]
pub extern "system" fn Java_com_dotnative_plugins_NativeChannels_registerNative(
    env: JNIEnv,
    class: JClass,
    id: jint,
) -> jint {
    let bridge = (|| -> jni::errors::Result<_> {
        Ok((Arc::new(env.get_java_vm()?), env.new_global_ref(class)?))
    })();
    let Ok(bridge) = bridge else {
        log(LOG_ERROR, "plugin channel registration failed");
        return -1;
    };
    PLUGIN_BRIDGE.with(|slot| *slot.borrow_mut() = Some(bridge));
    crate::plugins::dotnative_register_channel(id as u32, Some(dispatch_plugin))
}
#[no_mangle]
pub extern "system" fn Java_com_dotnative_plugins_NativeChannels_nativeReply(
    env: JNIEnv,
    _class: JClass,
    bytes: jni::objects::JByteArray,
) -> jint {
    let Ok(length) = env.get_array_length(&bytes) else {
        return -1;
    };
    if !(13..=1048588).contains(&length) {
        return -1;
    }
    let Ok(bytes) = env.convert_byte_array(bytes) else {
        return -1;
    };
    // SAFETY: pointer and length come from the same live Vec, which outlives the call;
    // the callee copies the bytes before returning.
    unsafe { crate::plugins::dotnative_plugin_reply(bytes.as_ptr(), bytes.len()) }
}

#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_accessibility(
    _env: JNIEnv,
    _class: JClass,
    motion: jint,
    scale: f32,
    contrast: jint,
) -> jint {
    // SAFETY: scalar-only call into the host runtime's exported entry point (no pointers);
    // JNI calls this on the Activity's main thread, the thread the runtime is bound to.
    unsafe { dotnative_app_accessibility(motion, scale, contrast) }
}
