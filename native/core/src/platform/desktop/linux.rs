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
pub(super) mod picker;
#[cfg(any(feature = "dev-host", feature = "managed-host"))]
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
#[cfg(any(feature = "dev-host", feature = "managed-host"))]
mod theme;
#[cfg(feature = "dev-host")]
mod virtual_list_smoke;
mod widgets;
use crate::platform::row_recycling::Recycling;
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
    pan: Option<interaction::Pan>,
    context: Option<interaction::Context>,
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
    /// The view was handed to another logical node (row recycling) and has not
    /// been configured for it yet. Consumed by `configure_node`.
    reused: bool,
    frame: Option<Frame>,
    parent: u32,
    hosted_type: String,
    sidebar: Option<gtk::Box>,
}
struct Registry {
    #[cfg(feature = "dev-host")]
    selection: picker::Selection,
    /// One state per live `Kind::Navigation` node (the navigation index).
    navigation: HashMap<u32, navigation::State>,
    host: gtk::Fixed,
    entries: HashMap<u32, Entry>,
    /// Row views of departed virtual-list rows, kept alive for a later row of
    /// the same shape, keyed by their last logical id. Exactly the ids
    /// `pool` holds; none is a live node. A parked root is detached from its
    /// cell, its descendants stay attached inside it.
    parked: HashMap<u32, Entry>,
    /// Which departed rows are parked (shared planner).
    pool: crate::platform::row_recycling::RowPool,
    /// Shared by every entry's callbacks; set while a sync mutates widgets.
    suppress: Rc<Cell<bool>>,
    /// The nodes the last successful sync applied (O(1) clone of the model).
    snapshot: crate::ids::SharedIdMap<Arc<Node>>,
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
            #[cfg(feature = "dev-host")]
            selection: None,
            navigation: HashMap::new(),
            host,
            entries: HashMap::new(),
            parked: HashMap::new(),
            pool: Default::default(),
            suppress: Rc::new(Cell::new(false)),
            snapshot: crate::ids::SharedIdMap::default(),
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
        #[cfg(feature = "dev-host")]
        picker::present(self, delta);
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
        let previous: crate::ids::SharedIdMap<Arc<Node>> = if delta.full {
            self.entries
                .iter()
                .filter_map(|(id, e)| e.applied.as_ref().map(|n| (*id, n.clone())))
                .collect()
        } else {
            self.snapshot.clone()
        };
        let (previous, rec) = self.plan_rows(engine, delta, previous);
        self.present_planned(engine, delta, &nodes, &previous, &rec)
    }
    /// Plans this commit's row view transfers and pool changes from the
    /// applied snapshot. Returns that snapshot extended with the last node of
    /// every revived view, in which each transfer's `old` resolves.
    ///
    /// A view keeps the construct-only accessible role of its widgets, so a
    /// pair whose roles differ is not transferred: a parked `old` is evicted,
    /// a live one is deleted with its commit, and `new` gets a fresh view.
    fn plan_rows(
        &mut self,
        engine: &Engine,
        delta: &crate::PresentDelta,
        applied: crate::ids::SharedIdMap<Arc<Node>>,
    ) -> (crate::ids::SharedIdMap<Arc<Node>>, Recycling) {
        let mut rec = self.pool.plan(&applied, engine, delta);
        let previous = rec.previous(&applied);
        let mut refused = Vec::new();
        rec.transfers.retain(|(old, new)| {
            let same = match (previous.get(old), engine.node(*new)) {
                (Some(old), Some(new)) => {
                    accessibility::map_role(old.semantics.role)
                        == accessibility::map_role(new.semantics.role)
                }
                _ => false,
            };
            if !same {
                refused.push(*old);
            }
            same
        });
        for old in refused {
            if rec.revived.iter().any(|(id, _)| *id == old) {
                rec.evicted.push(old);
            }
        }
        (previous, rec)
    }
    /// Applies a plan from `plan_rows`: syncs the widgets, then accessibility.
    fn present_planned(
        &mut self,
        engine: &Engine,
        delta: &crate::PresentDelta,
        nodes: &crate::ids::SharedIdMap<Arc<Node>>,
        previous: &crate::ids::SharedIdMap<Arc<Node>>,
        rec: &Recycling,
    ) -> Result<()> {
        self.semantic_nodes = self.semantic_count(engine, delta);
        let plan =
            accessibility::plan(previous, engine, &rec.transfers, delta, self.semantic_nodes);
        self.sync(engine, delta, nodes, rec)?;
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
#[cfg(any(feature = "dev-host", feature = "managed-host"))]
pub use preview::run_preview;
