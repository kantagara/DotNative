//! GTK4 objects are reference counted and confined to GTK's initializing thread.
//! Styles remain typed values. A fixed GTK reset prevents double-painted button chrome.
mod accessibility;
mod bars;
mod configure;
mod entry;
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
    collections::HashMap,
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
    navigation: HashMap<u32, navigation::State>,
    host: gtk::Fixed,
    entries: HashMap<u32, Entry>,
}
thread_local! { static REGISTRY: RefCell<Option<Registry>> = const { RefCell::new(None) }; }
impl Presenter for Registry {
    fn present(&mut self, engine: &mut Engine, _delta: &crate::PresentDelta) -> Result<()> {
        let plan = accessibility::plan(self, engine);
        self.sync(engine)?;
        accessibility::apply(self, engine, plan);
        crate::native_controls::decline(engine.take_actions());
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
