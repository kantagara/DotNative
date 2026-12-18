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
mod budget;
mod controls;
mod exports;
mod jni_bridge;
mod measure;
mod sync;
mod values;
use crate::{
    protocol::Command,
    session::{self, Presenter},
    Engine, Error, Result,
};
use jni::{
    objects::{GlobalRef, JObject},
    JNIEnv, JavaVM,
};
use jni_bridge::{context, err, log, take_exception, Bridge, LOG_ERROR, LOG_WARN, M};
use measure::NativeMeasurer;
use std::{cell::RefCell, collections::HashMap, rc::Rc, sync::OnceLock, thread::ThreadId};
use values::{color, face_weight, font_axes, native_kind, text_run_data};

/// Upper bound of live native node views (one GlobalRef each). ART's global
/// reference table holds ~51,200 entries for the whole process; the rest is left
/// for the runtime, plugins and platform views.
pub(crate) const MAX_ANDROID_VIEWS: usize = 40_000;

static VM: OnceLock<JavaVM> = OnceLock::new();
static MAIN_THREAD: OnceLock<ThreadId> = OnceLock::new();
struct Registry {
    bridge: Rc<Bridge>,
    views: HashMap<u32, GlobalRef>,
    mounted: HashMap<u32, String>,
    /// Row pool shared with the planner: which departed row views stay parked.
    pool: super::row_recycling::RowPool,
    /// Views of rows the pool parked in an earlier (or this) commit, by the id
    /// they last presented. Detached from the window (the root of each tree
    /// from its parent; descendants stay attached inside it), never visited by
    /// a live-node loop, still holding their `GlobalRef`.
    parked: HashMap<u32, Parked>,
    applied: imbl::HashMap<u32, std::sync::Arc<crate::Node>>,
    window_background: [u8; 4],
    frames: HashMap<u32, crate::engine::Frame>,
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
thread_local! {static REGISTRY:RefCell<Option<Registry>>=const{RefCell::new(None)};}

/// Builds the session on the Activity main thread: JNI handles, the engine with
/// its measurer, and the view registry. Called by `NativeHost.start`.
fn initialize(env: &mut JNIEnv, host: &JObject) -> Result<()> {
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
    if let Err(error) = crate::app_assets::init(env, host) {
        let _ = take_exception();
        log(
            LOG_WARN,
            &format!("application assets unavailable: {error}"),
        );
    }
    let bridge = Rc::new(Bridge::new(env, host)?);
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
            pool: Default::default(),
            parked: HashMap::new(),
            applied: imbl::HashMap::new(),
            window_background: [0; 4],
            frames: HashMap::new(),
            semantic: Default::default(),
            root: 0,
        })
    });
    Ok(())
}

impl Presenter for Registry {
    fn before_commit(&mut self, engine: &Engine, commands: &[Command<'_>]) -> Result<()> {
        budget::check_view_budget(engine, self.parked.len(), commands)
    }
    fn present(&mut self, e: &mut Engine, delta: &crate::PresentDelta) -> Result<()> {
        self.update_semantic(e, delta);
        // Rows that left in this or an earlier commit may be reused by rows that
        // enter now. Computed once: the accessibility plan and the sync phases
        // share it.
        let recycling = self.pool.plan(&self.applied, e, delta);
        let previous = recycling.previous(&self.applied);
        let plan = accessibility::plan(self, e, delta, &recycling.transfers, &previous);
        self.sync(e, delta, &recycling)?;
        accessibility::apply(self, e, plan)?;
        let actions = e.take_actions();
        if actions.is_empty() {
            return Ok(());
        }
        let vm = VM.get().ok_or(Error::Tree("Android VM unavailable"))?;
        let mut env = vm.get_env()?;
        self.run_actions(&mut env, actions)
    }
}
impl Registry {
    /// Keeps `semantic` in line with the committed tree (see `accessibility::plan`).
    fn update_semantic(&mut self, e: &Engine, delta: &crate::PresentDelta) {
        use crate::accessibility::has_semantics;
        if delta.full {
            self.semantic = e
                .nodes()
                .filter(|(_, n)| has_semantics(n))
                .map(|(id, _)| id)
                .collect();
            return;
        }
        for id in &delta.removed {
            self.semantic.remove(id);
        }
        for id in delta.created.iter().chain(delta.changed.iter()) {
            match e.node(*id) {
                Some(n) if has_semantics(n) => {
                    self.semantic.insert(*id);
                }
                _ => {
                    self.semantic.remove(id);
                }
            }
        }
    }
}
pub(crate) fn flush(bytes: &[u8]) -> Result<()> {
    session::flush_with(&REGISTRY, bytes)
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
