//! AppKit renderer. Flipped wrapper views give Taffy top-left logical coordinates.
//! Each leaf contains a real AppKit control; padding belongs to its wrapper.
//!
//! All AppKit calls below require the main thread, proven by `MainThreadMarker`; `unsafe`
//! blocks that are plain objc2 binding calls carry no further invariant, the others say why.
mod button;
mod context;
mod controls;
mod gestures;
mod interaction;
mod modal;
mod navigation;
#[cfg(feature = "dev-host")]
pub(crate) mod picker;
mod scroll;
#[cfg(feature = "dev-host")]
mod virtual_list_smoke;
#[cfg(feature = "dev-host")]
pub use virtual_list_smoke::run_virtual_list_smoke;
mod accessibility;
mod entry;
mod image;
mod measure;
mod sidebar;
mod style;
mod sync;
mod teardown;

mod text_view;
mod toolbar;
mod views;
use crate::platform::apple::{
    gradient::apply_gradient,
    kit::color,
    prototypes::Prototypes,
    sf_symbols,
    text::{attributed_text, line_break, max_lines, styled_font, text_alignment},
};
use crate::{AvailableSpace, Engine, Error, Kind, Measure, Node, Result, Size};
use objc2::{
    define_class, msg_send,
    rc::{autoreleasepool, Retained},
    sel, DefinedClass, MainThreadMarker, MainThreadOnly, Message,
};
use objc2_app_kit::{
    NSAppearanceCustomization, NSButton, NSColor, NSFont, NSLineBreakMode, NSTextField, NSView,
};
use objc2_core_foundation::{CGPoint, CGRect, CGSize};
use objc2_foundation::NSString;
use std::{
    cell::{Cell, RefCell},
    collections::{HashMap, HashSet},
    rc::Rc,
};

use button::*;
use entry::*;
pub(super) use image::decoded_image;
use interaction::*;
use measure::*;
use objc2::AnyThread;
use objc2_app_kit::{NSImage, NSImageScaling, NSImageView, NSScrollView, NSSlider, NSSwitch};
use objc2_foundation::{NSData, NSNotification};
use style::*;
use text_view::*;
use views::*;

struct Registry {
    _context: Option<context::ContextMonitor>,
    #[cfg(feature = "dev-host")]
    picker: Option<picker::Picker>,
    toolbar: Option<Retained<toolbar::NativeToolbar>>,
    navigation: HashMap<u32, navigation::State>,
    sheets: HashMap<u32, Retained<modal::SheetWindow>>,
    host: Retained<NSView>,
    entries: HashMap<u32, Entry>,
    /// Views of virtual list rows that left the tree and wait in `pool` for a row
    /// of their shape, by the id of the node they last presented. The phases
    /// never visit them (they see live nodes only); they are detached from the
    /// window.
    parked: HashMap<u32, Entry>,
    pool: crate::platform::row_recycling::RowPool,
    applied: crate::ids::SharedIdMap<std::sync::Arc<Node>>,
    frames: HashMap<u32, crate::engine::Frame>,
    root: u32,
    index: sync::Index,
    /// Keys of the accessibility state of views the last sync dropped.
    dropped_views: Vec<usize>,
    mtm: MainThreadMarker,
}
thread_local! {static REGISTRY:RefCell<Option<Registry>>=const {RefCell::new(None)};}
/// # Safety
/// Host is a live main-thread NSView, retained here for the session lifetime.
#[no_mangle]
pub unsafe extern "C" fn dotnative_macos_initialize(host: *mut NSView) -> i32 {
    let Some(mtm) = MainThreadMarker::new() else {
        return -1;
    };
    // SAFETY: the caller guarantees `host` is a live NSView (see `# Safety`); `retain` returns None for null.
    let Some(host) = (unsafe { Retained::retain(host) }) else {
        return -1;
    };
    if crate::initialize(Box::new(NativeMeasurer {
        radio: None,
        field: None,
        multiline: None,
        segments: None,
        toggle: None,
        slider: None,
        mtm,
        labels: Prototypes::default(),
        buttons: Prototypes::default(),
    }))
    .is_err()
    {
        return -1;
    }
    let status = REGISTRY.with(|r| {
        let Ok(mut r) = r.try_borrow_mut() else {
            return -1;
        };
        *r = Some(Registry {
            _context: context::ContextMonitor::install(),
            #[cfg(feature = "dev-host")]
            picker: picker::Picker::install(),
            toolbar: None,
            navigation: HashMap::new(),
            sheets: HashMap::new(),
            host,
            entries: HashMap::new(),
            parked: HashMap::new(),
            pool: Default::default(),
            applied: crate::ids::SharedIdMap::default(),
            frames: HashMap::new(),
            root: 0,
            index: Default::default(),
            dropped_views: Vec::new(),
            mtm,
        });
        0
    });
    if status != 0 {
        return status;
    }
    crate::platform::apple::locale::observe(mtm);
    0
}
/// The registry is the AppKit half of the shared flush: after the engine
/// commits a batch and reports layouts, the views are brought in line.
impl crate::session::Presenter for Registry {
    fn present(&mut self, engine: &mut Engine, delta: &crate::PresentDelta) -> Result<()> {
        self.update_index(engine, delta);
        let mut recycling = self.pool.plan(&self.applied, engine, delta);
        recycling.reuse_static_children(&self.applied, engine, delta);
        // Revived views present nodes the snapshot no longer holds.
        let previous = recycling.previous(&self.applied);
        let plan = accessibility::plan(self, &previous, engine, delta, &recycling.transfers);
        self.sync(engine, delta, &recycling)?;
        #[cfg(feature = "dev-host")]
        picker::present(self, delta);
        accessibility::apply(self, engine, plan, delta.full);
        controls::perform(engine.take_actions(), &self.host);
        Ok(())
    }
}
pub(crate) fn flush(bytes: &[u8]) -> Result<()> {
    crate::session::flush_with(&REGISTRY, bytes)
}
