//! JNI plumbing: logcat, error conversion, the cached `NativeHost` method
//! table and the `Bridge` that calls through it. All calls require the
//! Activity main thread.
use super::VM;
use crate::{Error, Result};
use jni::{
    objects::{GlobalRef, JClass, JMethodID, JObject, JString, JValue, JValueOwned},
    signature::{Primitive, ReturnType},
    sys::jvalue,
    JNIEnv,
};
use std::{
    cell::{Cell, RefCell},
    rc::Rc,
    sync::Mutex,
};

// --- logcat ---------------------------------------------------------------
pub(super) const LOG_WARN: i32 = 5;
pub(super) const LOG_ERROR: i32 = 6;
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
pub(super) fn context(operation: &'static str, node: u32) {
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
pub(super) fn take_exception() -> Option<String> {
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
pub(super) fn err(error: jni::errors::Error) -> Error {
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
    Bool,
    Object,
    Array,
}
macro_rules! methods {
    ($($variant:ident => ($name:literal, $sig:literal, $ret:ident, $owner:ident)),* $(,)?) => {
        #[derive(Clone, Copy)]
        #[repr(usize)]
        pub(super) enum M { $($variant),* }
        const METHODS: &[(&str, &str, Ret, Owner)] = &[$(($name, $sig, Ret::$ret, Owner::$owner)),*];
    };
}
methods! {
    RegisterFont => ("registerFont", "(Ljava/lang/String;Ljava/nio/ByteBuffer;)V", Void, Host),
    Measure => ("measure", "(ILjava/lang/String;FF[BLjava/lang/String;IZIIIFFI[BLjava/lang/String;IIIIIZ)[F", Array, Host),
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
    ScrollAnchor => ("scrollAnchor", "(Landroid/view/View;IFFZ)V", Void, Host),
    ScrollPolicy => ("scrollPolicy", "(Landroid/view/View;ZI)V", Void, Host),
    BackgroundImage => ("backgroundImage", "(Landroid/view/View;J[BIFF)Z", Bool, Host),
    Enabled => ("enabled", "(Landroid/view/View;Z)V", Void, Host),
    FontVariations => ("fontVariations", "(Landroid/view/View;Ljava/lang/String;)V", Void, Host),
    RichText => ("richText", "(Landroid/view/View;[B)V", Void, Host),
    Decoration => ("decoration", "(Landroid/view/View;[F[I[I)V", Void, Host),
    Image => ("image", "(Landroid/view/View;J[BFF)Z", Bool, Host),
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
    PostPresent => ("postPresent", "()V", Void, Host),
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
pub(super) struct Bridge {
    host: GlobalRef,
    host_class: GlobalRef,
    view_class: GlobalRef,
    /// `NativeHost$NodeView`, the only class `NativeHost.create` may return.
    node_view_class: GlobalRef,
    string_class: GlobalRef,
    methods: RefCell<Vec<Option<Rc<Resolved>>>>,
}
impl Bridge {
    pub(super) fn new(env: &mut JNIEnv, host: &JObject) -> Result<Self> {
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
    pub(super) fn view_class(&self) -> &JClass<'static> {
        self.view_class.as_obj().into()
    }
    pub(super) fn node_view_class(&self) -> &JClass<'static> {
        self.node_view_class.as_obj().into()
    }
    pub(super) fn string_class(&self) -> &JClass<'static> {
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
    pub(super) fn call<'local>(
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
            Ret::Bool => ReturnType::Primitive(Primitive::Boolean),
            Ret::Object => ReturnType::Object,
            Ret::Array => ReturnType::Array,
        };
        // SAFETY: the method ID was resolved from METHODS (for Owner::Target against
        // NodeView, whose instances are the only targets: checked after M::Create) and
        // the argument kinds were checked against that signature above.
        unsafe { env.call_method_unchecked(target, resolved.id, ret, &raw[..args.len()]) }
            .map_err(err)
    }
    pub(super) fn host<'local>(
        &self,
        env: &mut JNIEnv<'local>,
        method: M,
        node: u32,
        args: &[JValue],
    ) -> Result<JValueOwned<'local>> {
        self.call(env, self.host.as_obj(), method, node, args)
    }
}
