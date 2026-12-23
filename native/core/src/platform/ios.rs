//! UIKit presentation for committed engine state. All objects are main-thread-only.
//!
//! This root holds the registry state, `initialize`, the `Presenter` that runs
//! after each flush and the C export. The rest lives in child modules: `views`
//! (control subclasses), `image`, `text`, `style`, `measure` and `sync` (the
//! phases that apply an engine commit to UIKit).
//! All calls below require the main thread, proven by `MainThreadMarker`.
mod accessibility;
mod bottom_navigation;
mod collection;
mod controls;
mod delta;
mod gestures;
mod image;
mod measure;
mod modal;
mod navigation;
mod scroll;
mod style;
mod sync;

mod text_input;
mod views;
pub(super) use self::image::decoded_image;
pub use self::measure::NativeMeasurer;
use self::{
    style::{apply_style, apply_visual, configure_button, configure_label},
    views::{
        configure_field, configure_radio, create_view, NativeRadio, NativeTextField, PaddedLabel,
    },
};
use crate::platform::apple::{
    gradient::apply_gradient,
    kit::color,
    prototypes::Prototypes,
    sf_symbols,
    text::{attributed_text, line_break, max_lines, styled_font, text_alignment},
};
use crate::{
    session::{self, Presenter},
    AvailableSpace, Engine, Error, Kind, Measure, Node, Result, Size, Style,
};
use objc2::{
    define_class, msg_send,
    rc::{autoreleasepool, Retained},
    sel, DefinedClass, MainThreadMarker, MainThreadOnly,
};
use objc2_core_foundation::{CGFloat, CGPoint, CGRect, CGSize};
use objc2_foundation::{NSInteger, NSString};
use objc2_ui_kit::{
    UIButton, UIButtonType, UIColor, UIControlEvents, UIControlState, UIEdgeInsets, UIFont,
    UILabel, UIView, UIViewAutoresizing,
};
use objc2_ui_kit::{
    UIImage, UIImageView, UIScrollView, UISlider, UISwitch, UITextField, UIViewContentMode,
};
use std::{
    cell::Cell,
    collections::{HashMap, HashSet},
};

/// Owns one retain per node. UIKit also retains attached subviews; deletion must
/// detach AND release the registry retain. The supplied host is runner-owned and
/// must not be one of this registry's managed views or have layout constraints on them.
pub struct NativeRegistry {
    views: HashMap<u32, Retained<UIView>>,
    hosted: HashMap<u32, (String, Retained<UIView>)>,
    backgrounds: HashMap<u32, Option<crate::platform::apple::background::Background>>,
    /// Departed virtual-list rows whose views are kept for a later row of the
    /// same shape (`platform::row_recycling`).
    pool: crate::platform::row_recycling::RowPool,
    /// The views (and the per-view map entries `rebind` moves) of exactly the
    /// ids `pool` holds, keyed by the id they last presented. Never part of
    /// `views`, so every loop over the live maps sees live nodes only. A parked
    /// row root is detached from its parent; its descendants stay inside it.
    parked: HashMap<u32, ParkedView>,
    applied: crate::ids::SharedIdMap<std::sync::Arc<Node>>,
    frames: HashMap<u32, crate::engine::Frame>,
    modals: HashMap<u32, Retained<modal::ModalController>>,
    /// Nodes of the committed tree with accessibility semantics (maintained from the delta).
    semantic_nodes: usize,
    /// Navigation nodes to revisit on the next present although unchanged: a
    /// transition or stack change was still in flight at their last sync.
    nav_busy: HashSet<u32>,
    /// Non-virtual scroll views and the adjusted content inset their content was last sized
    /// with. UIKit changes the inset (bar, safe area, keyboard) without an engine change.
    scroll_insets: HashMap<u32, UIEdgeInsets>,
    host: Retained<UIView>,
    mounted_root: u32,
    mtm: MainThreadMarker,
}
/// What `rebind` moves from one id to another besides the node-state caches.
struct ParkedView {
    view: Retained<UIView>,
    background: Option<Option<crate::platform::apple::background::Background>>,
    hosted: Option<(String, Retained<UIView>)>,
}
impl NativeRegistry {
    pub fn new(host: Retained<UIView>, mtm: MainThreadMarker) -> Self {
        Self {
            views: HashMap::new(),
            hosted: HashMap::new(),
            backgrounds: HashMap::new(),
            pool: crate::platform::row_recycling::RowPool::adapting(),
            parked: HashMap::new(),
            applied: crate::ids::SharedIdMap::default(),
            frames: HashMap::new(),
            modals: HashMap::new(),
            semantic_nodes: 0,
            nav_busy: HashSet::new(),
            scroll_insets: HashMap::new(),
            host,
            mounted_root: 0,
            mtm,
        }
    }
    pub fn view(&self, id: u32) -> Option<&UIView> {
        self.views.get(&id).map(|v| &**v)
    }
    pub fn len(&self) -> usize {
        self.views.len()
    }
    pub fn is_empty(&self) -> bool {
        self.views.is_empty()
    }
}
impl Drop for NativeRegistry {
    fn drop(&mut self) {
        for (id, (name, child)) in self.hosted.iter() {
            crate::platform_view::detach(*id, name, Retained::as_ptr(child).cast());
        }
        for (id, parked) in self.parked.iter() {
            if let Some((name, child)) = &parked.hosted {
                crate::platform_view::detach(*id, name, Retained::as_ptr(child).cast());
            }
        }
        for view in self.views.values() {
            view.removeFromSuperview();
        }
    }
}

thread_local! {
    static REGISTRY: std::cell::RefCell<Option<NativeRegistry>> = const { std::cell::RefCell::new(None) };
}
/// Drops decoded images that no view shows. Main thread; does nothing during a commit.
pub(crate) fn release_unused_images() {
    REGISTRY.with(|slot| {
        if let Ok(Some(registry)) = slot.try_borrow().as_deref() {
            image::release_unused(registry.applied.values());
        }
    });
}

/// Runner setup before any C# flush. The host's bounds must match SET_VIEWPORT;
/// safe-area placement is the runner's responsibility. Button actions enqueue node IDs for the managed display tick.
pub fn initialize(host: Retained<UIView>, mtm: MainThreadMarker) -> Result<()> {
    crate::initialize(Box::new(NativeMeasurer::new(mtm, host.clone())))?;
    REGISTRY.with(|slot| *slot.borrow_mut() = Some(NativeRegistry::new(host, mtm)));
    crate::platform::apple::locale::observe(mtm);
    Ok(())
}

impl Presenter for NativeRegistry {
    fn present(&mut self, engine: &mut Engine, delta: &crate::PresentDelta) -> Result<()> {
        let visit = delta::Visit::new(engine, delta);
        // One recycling plan serves the accessibility plan and the sync phases:
        // both read the same `applied` snapshot and committed tree. `previous`
        // also resolves the nodes of revived (earlier parked) views.
        let recycling = self.pool.plan(&self.applied, engine, delta);
        let previous = recycling.previous(&self.applied);
        let plan =
            accessibility::plan(self, engine, delta, &visit, &recycling.transfers, &previous);
        self.sync_delta(engine, delta, &visit, &recycling)?;
        accessibility::apply(self, engine, plan, delta.full);
        let actions = engine.take_actions();
        controls::run(actions, &self.host, |id| self.views.get(&id).cloned());
        Ok(())
    }
}

pub(crate) fn flush(bytes: &[u8]) -> Result<()> {
    session::flush_with(&REGISTRY, bytes)
}

/// Initialize the process-lifetime iOS session from an Objective-C runner.
///
/// # Safety
/// `host` must be a live UIView on the OS main thread. It is borrowed here and
/// retained for the session. No managed object or video buffer crosses this API.
#[no_mangle]
pub unsafe extern "C" fn dotnative_ios_initialize(host: *mut UIView) -> i32 {
    // The panic path aborts immediately; no potentially inconsistent UIKit state
    // is observed after unwinding. This assertion is not used for recovery.
    let result = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| -> Result<()> {
        let mtm = MainThreadMarker::new()
            .ok_or(Error::Tree("iOS initialization requires main thread"))?;
        // SAFETY: caller guarantees a live UIView; retain returns None for nil.
        let host = unsafe { Retained::retain(host) }.ok_or(Error::Tree("nil iOS host"))?;
        initialize(host, mtm)
    }));
    match result {
        Ok(Ok(())) => 0,
        Ok(Err(error)) => {
            eprintln!("DotNative initialization failed: {error}");
            -1
        }
        Err(_) => {
            eprintln!("DotNative initialization panic");
            std::process::abort();
        }
    }
}
