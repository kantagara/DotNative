//! GTK4 objects are reference counted and confined to GTK's initializing thread.
//! Styles remain typed values. A fixed GTK reset prevents double-painted button chrome.
mod accessibility;
mod bars;
mod configure;
mod entry;
mod incremental;
mod interaction;
mod measure;
mod navigation;
#[cfg(feature = "dev-host")]
mod preview;
#[cfg(feature = "dev-host")]
mod radio_smoke;
mod scroll;
#[cfg(feature = "dev-host")]
mod smoke;
#[cfg(feature = "dev-host")]
mod smoke_controls;
#[cfg(feature = "dev-host")]
mod smoke_pixels;
mod surface;
mod sync;
mod text;
mod text_input;
#[cfg(feature = "dev-host")]
mod theme;
#[cfg(feature = "dev-host")]
mod virtual_list_smoke;
mod widgets;
use crate::session::Presenter;
use crate::{Engine, Error, Frame, Node, Result};
use gtk::{glib, prelude::*, subclass::prelude::*};
#[cfg(feature = "dev-host")]
use measure::NativeMeasurer;
use std::{
    cell::{Cell, RefCell},
    collections::{HashMap, HashSet},
    rc::Rc,
    sync::Arc,
};
use surface::Surface;

struct Entry {
    cells: crate::platform::cell_pool::CellPool<gtk::Fixed>,
    scroll_binding: Option<scroll::Binding>,
    surface: Surface,
    content: gtk::Fixed,
    scroll: Option<gtk::ScrolledWindow>,
    control: Option<gtk::Widget>,
    suppress: Rc<Cell<bool>>,
    radio_anchor: Option<gtk::CheckButton>,
    radio_group: Option<gtk::CheckButton>,
    applied: Option<Arc<Node>>,
    frame: Option<Frame>,
    parent: u32,
    hosted_type: String,
    sidebar: Option<gtk::Box>,
}
struct Registry {
    /// One state per live `Kind::Navigation` node (the navigation index).
    navigation: HashMap<u32, navigation::State>,
    host: gtk::Fixed,
    entries: HashMap<u32, Entry>,
    /// Shared by every entry's callbacks; set while a sync mutates widgets.
    suppress: Rc<Cell<bool>>,
    /// The nodes the last successful sync applied (O(1) clone of the model).
    snapshot: imbl::HashMap<u32, Arc<Node>>,
    /// Live nodes with `virtual_list`.
    lists: HashSet<u32>,
    /// Entries that own a scroll binding.
    scrolls: HashSet<u32>,
    /// The cell hosting each realized virtual-list row.
    row_hosts: HashMap<u32, gtk::Fixed>,
    /// Live nodes with accessibility semantics or actions.
    semantic_nodes: usize,
}
impl Registry {
    fn new(host: gtk::Fixed) -> Self {
        Self {
            navigation: HashMap::new(),
            host,
            entries: HashMap::new(),
            suppress: Rc::new(Cell::new(false)),
            snapshot: imbl::HashMap::new(),
            lists: HashSet::new(),
            scrolls: HashSet::new(),
            row_hosts: HashMap::new(),
            semantic_nodes: 0,
        }
    }
}
thread_local! { static REGISTRY: RefCell<Option<Registry>> = const { RefCell::new(None) }; }
impl Presenter for Registry {
    fn present(&mut self, engine: &mut Engine, delta: &crate::PresentDelta) -> Result<()> {
        self.present_delta(engine, delta)?;
        crate::native_controls::decline(engine.take_actions());
        Ok(())
    }
}
impl Registry {
    /// Syncs the widgets, then applies accessibility, for what `delta` names.
    fn present_delta(&mut self, engine: &Engine, delta: &crate::PresentDelta) -> Result<()> {
        let nodes = engine.presentation_nodes();
        self.update_indexes(delta, &nodes);
        // The previous state: every entry's applied node, which after a
        // successful sync equals `snapshot`.
        let previous: imbl::HashMap<u32, Arc<Node>> = if delta.full {
            self.entries
                .iter()
                .filter_map(|(id, e)| e.applied.as_ref().map(|n| (*id, n.clone())))
                .collect()
        } else {
            self.snapshot.clone()
        };
        let lists = self.recycling_lists(engine, delta);
        let recycled = incremental::recycle(&previous, engine, delta, lists);
        self.semantic_nodes = self.semantic_count(engine, delta);
        let plan = accessibility::plan(&previous, engine, &recycled, delta, self.semantic_nodes);
        self.sync(engine, delta, &nodes, &recycled)?;
        accessibility::apply(self, engine, plan);
        Ok(())
    }
}
pub(crate) fn flush(bytes: &[u8]) -> Result<()> {
    if !gtk::is_initialized_main_thread() {
        return Err(Error::Tree("GTK requires its main thread"));
    }
    crate::session::flush_with(&REGISTRY, bytes)
}
#[cfg(feature = "dev-host")]
pub use preview::run_preview;
