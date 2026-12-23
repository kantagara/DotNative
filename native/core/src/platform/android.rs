//! Android JNI adapter. GlobalRefs own native Views; no local JNI reference
//! escapes a call frame. Views belong to the Activity main thread. The app and its layout run
//! there too, or on a thread of their own (`com.dotnative.appThread`):
//! `layout` commits batches on the app's thread, `presentation` shows them on the main thread.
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
mod budget;
mod controls;
mod exports;
mod jni_bridge;
mod layout;
mod measure;
mod presentation;
mod sync;
mod values;
use crate::ids::IdMap;
use crate::{Error, Result};
use jni::{
    objects::{GlobalRef, JObject, WeakRef},
    JNIEnv, JavaVM,
};
use jni_bridge::{context, err, log, take_exception, Bridge, LOG_ERROR, LOG_WARN, M};
pub(crate) use layout::flush;
use std::{
    cell::RefCell,
    rc::Rc,
    sync::{Mutex, OnceLock},
    thread::ThreadId,
};
use values::{color, face_weight, font_axes, native_kind, text_run_data};

/// Upper bound of live native node views (one GlobalRef each). ART's global
/// reference table holds ~51,200 entries for the whole process; the rest is left
/// for the runtime, plugins and platform views.
pub(crate) const MAX_ANDROID_VIEWS: usize = 40_000;

static VM: OnceLock<JavaVM> = OnceLock::new();
static MAIN_THREAD: OnceLock<ThreadId> = OnceLock::new();
struct Registry {
    bridge: Rc<Bridge>,
    views: IdMap<GlobalRef>,
    mounted: IdMap<String>,
    /// Row pool shared with the planner: which departed row views stay parked.
    pool: super::row_recycling::RowPool,
    /// Views of rows the pool parked in an earlier (or this) commit, by the id
    /// they last presented. Detached from the window (the root of each tree
    /// from its parent; descendants stay attached inside it), never visited by
    /// a live-node loop, still holding their `GlobalRef`.
    parked: IdMap<Parked>,
    applied: crate::ids::SharedIdMap<std::sync::Arc<crate::Node>>,
    window_background: [u8; 4],
    frames: IdMap<crate::engine::Frame>,
    /// Live nodes that carry accessibility semantics or actions; rebuilt on a
    /// full present and otherwise maintained from the delta.
    semantic: std::collections::HashSet<u32>,
    root: u32,
}
/// What `rebind` moves for a view: the view and the platform view type it mounted.
struct Parked {
    view: GlobalRef,
    mounted: Option<String>,
}

/// The Activity of the running session, for calls from other threads.
static HOST: Mutex<Option<WeakRef>> = Mutex::new(None);

/// Frees what the host keeps for views that are gone. Waits for the main thread, so call it
/// from another one; does nothing without a session.
pub(crate) fn release_unused_memory() {
    let host = HOST.lock().ok().and_then(|host| host.clone());
    let (Some(vm), Some(host)) = (VM.get(), host) else {
        return;
    };
    let Ok(mut env) = vm.attach_current_thread() else {
        return;
    };
    let Ok(Some(host)) = host.upgrade_local(&env) else {
        return;
    };
    let released = env.call_method(&host, "releaseUnusedMemory", "()V", &[]);
    if let Err(error) = released {
        let _ = env.exception_clear();
        log(
            LOG_WARN,
            &format!("unused memory was not released: {error}"),
        );
    }
}

thread_local! {static REGISTRY:RefCell<Option<Registry>>=const{RefCell::new(None)};}

/// Prepares a session on the Activity main thread: JNI handles and the view registry. The app's
/// thread adds the engine (`layout::initialize`). Called by `NativeHost.attach`.
fn initialize(env: &mut JNIEnv, host: &JObject) -> Result<()> {
    context("attach", 0);
    if !is_main_looper(env)? {
        return Err(Error::Tree("Android requires main looper"));
    }
    // Activity recreation is allowed only after stop has released the old session.
    if REGISTRY.with(|r| r.borrow().is_some()) {
        return Err(Error::AlreadyInitialized);
    }
    if VM.get().is_none() {
        let _ = VM.set(env.get_java_vm()?);
    }
    let _ = MAIN_THREAD.set(std::thread::current().id());
    // Packaged assets are read natively; a failure only means managed code finds none.
    if let Err(error) = crate::app_assets::init(env, host) {
        let _ = take_exception();
        log(
            LOG_WARN,
            &format!("application assets unavailable: {error}"),
        );
    }
    let bridge = Rc::new(Bridge::new(env, host)?);
    if let Ok(mut current) = HOST.lock() {
        *current = env.new_weak_ref(host)?;
    }
    REGISTRY.with(|r| *r.borrow_mut() = Some(Registry::new(bridge)));
    Ok(())
}

fn is_main_looper(env: &mut JNIEnv) -> Result<bool> {
    let mut looper = |getter| -> Result<JObject> {
        Ok(env
            .call_static_method("android/os/Looper", getter, "()Landroid/os/Looper;", &[])?
            .l()?)
    };
    let (current, main) = (looper("myLooper")?, looper("getMainLooper")?);
    Ok(env.is_same_object(current, main)?)
}

impl Registry {
    fn new(bridge: Rc<Bridge>) -> Self {
        Self {
            bridge,
            views: IdMap::default(),
            mounted: IdMap::default(),
            pool: crate::platform::row_recycling::RowPool::adapting(),
            parked: IdMap::default(),
            applied: crate::ids::SharedIdMap::default(),
            window_background: [0; 4],
            frames: IdMap::default(),
            semantic: Default::default(),
            root: 0,
        }
    }
}

fn on_main() -> bool {
    MAIN_THREAD
        .get()
        .is_some_and(|main| *main == std::thread::current().id())
}
/// Native events come from views, which belong to the main thread.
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
