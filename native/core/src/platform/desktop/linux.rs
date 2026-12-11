//! GTK4 objects are reference counted and confined to GTK's initializing thread.
//! Styles remain typed values. A fixed GTK reset prevents double-painted button chrome.
mod accessibility;
mod bars;
mod configure;
mod interaction;
mod navigation;
#[cfg(feature = "dev-host")]
mod radio_smoke;
mod scroll;
mod surface;
mod text;
mod text_input;
#[cfg(feature = "dev-host")]
mod theme;
#[cfg(feature = "dev-host")]
mod virtual_list_smoke;
mod widgets;
use crate::session::Presenter;
use crate::{AvailableSpace, Engine, Error, Frame, Kind, Measure, Node, Result, Size};
use bars::desktop_sidebar;
use configure::{configure_control, line_limited, line_limited_height};
use gtk::{glib, prelude::*, subclass::prelude::*};
use std::{
    cell::{Cell, RefCell},
    collections::HashMap,
    rc::Rc,
    sync::Arc,
};
use surface::{draw_borders, Surface};
use text::attributes;
use widgets::{header, image, native_control};

#[derive(Default)]
struct NativeMeasurer {
    prototypes: HashMap<u8, gtk::Widget>,
}
impl Measure for NativeMeasurer {
    // Optional presentation degrades; only invalid input rejects a batch.
    fn validate_style(&self, node: &Node) -> Result<()> {
        if node.kind == Kind::TextField && node.text_input.multiline() {
            super::warn_once("GTK: multiline TextField renders as a single-line entry");
        }
        if node.kind != Kind::Text
            && node.typography.max_lines > 0
            && matches!(node.typography.overflow, 1 | 2)
        {
            super::warn_once("GTK: line limits with wrap/clip overflow apply to Text only");
        }
        super::font_assets_linux::register(node)
    }
    fn measure(
        &mut self,
        node: &Node,
        known: Size<Option<f32>>,
        available: Size<AvailableSpace>,
    ) -> Result<Size<f32>> {
        if node.kind == Kind::PlatformView {
            return Ok(Size {
                width: known.width.unwrap_or(0.),
                height: known.height.unwrap_or(0.),
            });
        }
        // GTK has no Picker/DatePicker/WebView backend yet: empty layout slots.
        if let Some(size) = crate::native_controls::placeholder_size(node, known) {
            return Ok(size);
        }
        // Detached prototypes are bounded by control kind; images/headers retain no cache.
        let reusable = matches!(
            node.kind,
            Kind::Text
                | Kind::Button
                | Kind::TextField
                | Kind::Switch
                | Kind::Slider
                | Kind::RadioButton
        );
        let widget = if reusable {
            if let Some(widget) = self.prototypes.get(&(node.kind as u8)) {
                configure_control(widget, node);
                widget.clone()
            } else {
                let widget = native_control(node, 0, Rc::new(Cell::new(true)))?
                    .ok_or(Error::Measurement("unsupported GTK leaf"))?;
                self.prototypes.insert(node.kind as u8, widget.clone());
                widget
            }
        } else {
            native_control(node, 0, Rc::new(Cell::new(true)))?
                .ok_or(Error::Measurement("unsupported GTK leaf"))?
        };
        let (minimum, natural, _, _) = widget.measure(gtk::Orientation::Horizontal, -1);
        let width = known
            .width
            .unwrap_or(match available.width {
                AvailableSpace::Definite(width) => (natural as f32).min(width).max(0.),
                AvailableSpace::MinContent => minimum as f32,
                AvailableSpace::MaxContent => natural as f32,
            })
            .max(0.);
        // GTK sizes are integral. Measuring height for the ceiled width matches
        // the ceiled size_request the frame is later allocated with.
        let (_, mut height, _, _) = widget.measure(gtk::Orientation::Vertical, width.ceil() as i32);
        if line_limited(node) {
            if let Some(limited) = line_limited_height(&widget, node, width.ceil() as i32) {
                height = height.min(limited);
            }
        }
        Ok(Size {
            width,
            height: known.height.unwrap_or(height as f32).max(0.),
        })
    }
}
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
impl Entry {
    fn set_radio_group(&mut self, anchor: &gtk::CheckButton) {
        if self.radio_group.as_ref() == Some(anchor) {
            return;
        }
        let choice = self
            .control
            .as_ref()
            .unwrap()
            .downcast_ref::<gtk::CheckButton>()
            .unwrap();
        // GTK does not unlink an existing group when joining another. Rejoining
        // three siblings on every commit creates a cyclic list and hangs focus
        // traversal/activation. Detach first, and only regroup on membership changes.
        choice.set_group(None::<&gtk::CheckButton>);
        choice.set_group(Some(anchor));
        self.radio_group = Some(anchor.clone());
    }

    fn new(node: &Node, id: u32) -> Result<Self> {
        let surface: Surface = match accessibility::map_role(node.semantics.role) {
            Some(role) => glib::Object::builder()
                .property("accessible-role", role)
                .build(),
            None => glib::Object::new(),
        };
        let suppress = Rc::new(Cell::new(true));
        let control = native_control(node, id, suppress.clone())?;
        if let Some(control) = &control {
            surface.put(control, 0., 0.);
        }
        let radio_anchor = if node.kind == Kind::RadioButton {
            let anchor = gtk::CheckButton::new();
            control
                .as_ref()
                .unwrap()
                .downcast_ref::<gtk::CheckButton>()
                .unwrap()
                .set_group(Some(&anchor));
            Some(anchor)
        } else {
            None
        };
        let (content, scroll) = if node.kind == Kind::ScrollView {
            let content = gtk::Fixed::new();
            let scroll = gtk::ScrolledWindow::new();
            scroll.set_overlay_scrolling(true);
            scroll.set_child(Some(&content));
            scroll.set_kinetic_scrolling(true);
            surface.put(&scroll, 0., 0.);
            (content, Some(scroll))
        } else {
            (surface.clone().upcast::<gtk::Fixed>(), None)
        };
        let scroll_binding = scroll
            .as_ref()
            .map(|view| scroll::Binding::new(view, &surface, id, suppress.clone()));
        let sidebar = (node.kind == Kind::DesktopNavigation).then(|| {
            let sidebar = gtk::Box::new(gtk::Orientation::Vertical, 4);
            sidebar.set_margin_top(8);
            sidebar.set_margin_bottom(8);
            sidebar.set_margin_start(6);
            sidebar.set_margin_end(6);
            surface.put(&sidebar, 0., 0.);
            sidebar
        });
        Ok(Self {
            cells: Default::default(),
            scroll_binding,
            surface,
            content,
            scroll,
            control,
            suppress,
            radio_group: radio_anchor.clone(),
            radio_anchor,
            applied: None,
            frame: None,
            parent: 0,
            hosted_type: String::new(),
            sidebar,
        })
    }
}
struct Registry {
    navigation: HashMap<u32, navigation::State>,
    host: gtk::Fixed,
    entries: HashMap<u32, Entry>,
}
thread_local! { static REGISTRY: RefCell<Option<Registry>> = const { RefCell::new(None) }; }
impl Registry {
    fn sync(&mut self, engine: &Engine) -> Result<()> {
        let hierarchy = super::hierarchy(engine)?;
        let nodes = engine.presentation_nodes();
        for entry in self.entries.values() {
            entry.suppress.set(true);
        }
        let previous = self
            .entries
            .iter()
            .filter_map(|(id, e)| e.applied.as_ref().map(|n| (*id, n.clone())))
            .collect();
        for (old, new) in crate::platform::row_recycling::plan(&previous, engine) {
            if let Some(mut entry) = self.entries.remove(&old) {
                if !entry.hosted_type.is_empty() {
                    if let Some(control) = &entry.control {
                        crate::platform_view::rebind(
                            old,
                            new,
                            &entry.hosted_type,
                            control.as_ptr().cast(),
                        );
                    }
                }
                entry.applied = None;
                entry.frame = None;
                self.entries.insert(new, entry);
                crate::events::rebind(old, new);
            }
        }
        crate::events::retain_bindings(|id| engine.node(id).is_some());
        for (id, _, _) in &hierarchy {
            if !self.entries.contains_key(id) {
                self.entries.insert(*id, Entry::new(&nodes[id], *id)?);
            }
        }
        let mut row_hosts = HashMap::new();
        for (_, list) in engine.nodes().filter(|(_, n)| n.virtual_list) {
            let document = list.children[0];
            let rows = &nodes[&document].children;
            let entry = self.entries.get_mut(&document).unwrap();
            entry.cells.sync(
                rows,
                || Ok(gtk::Fixed::new()),
                |cell| {
                    while let Some(child) = cell.first_child() {
                        cell.remove(&child);
                    }
                    if let Some(parent) = cell.parent().and_downcast::<gtk::Fixed>() {
                        parent.remove(cell);
                    }
                },
            )?;
            for id in rows {
                let cell = entry.cells.get(*id);
                let f = engine.frame(*id)?;
                if cell.parent().is_none() {
                    entry.content.put(cell, 0., 0.);
                }
                entry.content.move_(cell, f.x as f64, f.y as f64);
                cell.set_size_request(f.width.ceil() as i32, f.height.ceil() as i32);
                row_hosts.insert(*id, cell.clone());
            }
        }
        // Reparent survivors before removing obsolete ancestors. Keyed controls
        // keep their GTK object, focus, selection and scroll adjustments.
        for (id, parent, _) in &hierarchy {
            let destination = if let Some(cell) = row_hosts.get(id) {
                cell.clone()
            } else if *parent == 0 {
                self.host.clone()
            } else {
                self.entries[parent].content.clone()
            };
            let entry = self.entries.get_mut(id).unwrap();
            if entry.surface.parent().as_ref() != Some(destination.upcast_ref()) {
                if let Some(old) = entry.surface.parent().and_downcast::<gtk::Fixed>() {
                    old.remove(&entry.surface);
                }
                destination.put(&entry.surface, 0., 0.);
                entry.frame = None;
            }
            entry.parent = *parent;
        }
        self.entries.retain(|id, entry| {
            if nodes.contains_key(id) {
                true
            } else {
                if let Some(parent) = entry.surface.parent().and_downcast::<gtk::Fixed>() {
                    parent.remove(&entry.surface);
                }
                false
            }
        });
        for (id, node) in engine.nodes() {
            if node.kind.is_container() {
                let mut previous: Option<gtk::Widget> = None;
                for child in &node.paint_children {
                    let view: gtk::Widget = row_hosts
                        .get(child)
                        .map(|v| v.clone().upcast())
                        .unwrap_or_else(|| self.entries[child].surface.clone().upcast());
                    view.insert_after(&self.entries[&id].content, previous.as_ref());
                    previous = Some(view);
                }
                let anchor = node
                    .children
                    .iter()
                    .find_map(|child| self.entries[child].radio_anchor.clone());
                for child in &node.children {
                    let entry = self.entries.get_mut(child).unwrap();
                    if entry.radio_anchor.is_some() {
                        entry.set_radio_group(anchor.as_ref().unwrap());
                    }
                }
            }
        }
        for (id, parent, logical_frame) in &hierarchy {
            let mut local_frame = *logical_frame;
            if row_hosts.contains_key(id) {
                local_frame.x = 0.;
                local_frame.y = 0.;
            }
            let frame = &local_frame;
            let node = &nodes[id];
            let destination = if let Some(cell) = row_hosts.get(id) {
                cell.clone()
            } else if *parent == 0 {
                self.host.clone()
            } else {
                self.entries[parent].content.clone()
            };
            let entry = self.entries.get_mut(id).unwrap();
            let changed = entry
                .applied
                .as_ref()
                .is_none_or(|old| !Arc::ptr_eq(old, node));
            if changed {
                entry.surface.imp().style.set(node.style);
                entry.surface.imp().decoration.set(node.decoration);
                entry.surface.imp().visual.set(node.visual);
                *entry.surface.imp().gradient.borrow_mut() = node.gradient.clone();
                if node.kind != Kind::NavigationPage {
                    entry.surface.set_opacity(node.visual.opacity as f64);
                }
                entry.surface.set_visible(node.behavior.visibility == 0);
                entry
                    .surface
                    .set_overflow(if node.visual.clip || line_limited(node) {
                        gtk::Overflow::Hidden
                    } else {
                        gtk::Overflow::Visible
                    });
                if entry
                    .applied
                    .as_ref()
                    .is_none_or(|old| old.background_image != node.background_image)
                {
                    *entry.surface.imp().background_image.borrow_mut() =
                        if node.background_image.is_empty() {
                            None
                        } else {
                            image(&node.background_asset())?
                                .paintable()
                                .and_downcast::<gtk::gdk::Texture>()
                        };
                }
                entry.surface.imp().background_fit.set(node.background_fit);
                entry.surface.queue_draw();
                if node.kind == Kind::PlatformView
                    && entry.hosted_type.as_str() != node.platform_view.as_ref()
                {
                    if let Some(control) = entry.control.take() {
                        crate::platform_view::detach(
                            *id,
                            &entry.hosted_type,
                            control.as_ptr().cast(),
                        );
                        entry.surface.remove(&control);
                    }
                    entry.hosted_type = node.platform_view.to_string();
                    entry.control = crate::platform_view::create(*id, node.platform_view.as_ref())
                        .map(|pointer| unsafe {
                            use gtk::glib::translate::FromGlibPtrFull;
                            gtk::Widget::from_glib_full(pointer.as_ptr().cast())
                        });
                    if let Some(control) = &entry.control {
                        entry.surface.put(control, 0., 0.);
                    }
                }
                if let Some(sidebar) = &entry.sidebar {
                    if entry.applied.as_ref().is_none_or(|old| {
                        old.desktop_navigation != node.desktop_navigation
                            || old.enabled != node.enabled
                    }) {
                        desktop_sidebar(sidebar, node, *id, &entry.suppress);
                    }
                }
                if node.kind == Kind::NavigationHeader
                    || (node.kind == Kind::BottomNavigationBar
                        && entry
                            .applied
                            .as_ref()
                            .is_none_or(|old| old.bottom_navigation != node.bottom_navigation))
                    || (node.kind == Kind::Image
                        && entry
                            .applied
                            .as_ref()
                            .is_none_or(|old| old.image != node.image))
                {
                    if let Some(control) = entry.control.take() {
                        entry.surface.remove(&control);
                    }
                    entry.control = native_control(node, *id, entry.suppress.clone())?;
                    if let Some(control) = &entry.control {
                        entry.surface.put(control, 0., 0.);
                    }
                    entry.frame = None;
                }
                if let Some(control) = &entry.control {
                    // Entries, switches, scales and label wrapping follow the
                    // node's resolved direction (GTK ignores unchanged values).
                    control.set_direction(if node.is_rtl() {
                        gtk::TextDirection::Rtl
                    } else {
                        gtk::TextDirection::Ltr
                    });
                    configure_control(control, node);
                    if node.kind == Kind::Image {
                        let image = control.downcast_ref::<gtk::Image>().unwrap();
                        *entry.surface.imp().image.borrow_mut() =
                            image.paintable().and_downcast::<gtk::gdk::Texture>();
                        entry.surface.imp().image_fit.set(node.image_fit);
                        entry.surface.imp().image_tint.set(node.image_tint);
                        control.set_visible(false);
                    }
                }
            }
            if changed || entry.frame != Some(*frame) {
                let v = node.visual;
                let mut transform = gtk::gsk::Transform::new()
                    .translate(&gtk::graphene::Point::new(
                        frame.x + v.translate_x + frame.width / 2.,
                        frame.y + v.translate_y + frame.height / 2.,
                    ))
                    .rotate(v.rotation)
                    .scale(
                        if node.mirrored() {
                            -v.scale_x
                        } else {
                            v.scale_x
                        },
                        v.scale_y,
                    );
                // A matrix step is classified as an unknown (3D) transform, which
                // the cairo renderer cannot draw and fills with its pink fallback.
                // Only real projections pay for it.
                if node.projection != IDENTITY_PROJECTION {
                    transform =
                        transform.matrix(&gtk::graphene::Matrix::from_float(node.projection));
                }
                let transform = transform.translate(&gtk::graphene::Point::new(
                    -frame.width / 2.,
                    -frame.height / 2.,
                ));
                if node.kind != Kind::NavigationPage || entry.frame.is_none() {
                    destination.set_child_transform(&entry.surface, Some(&transform));
                }
                entry
                    .surface
                    .set_size_request(frame.width.ceil() as i32, frame.height.ceil() as i32);
                if let Some(control) = &entry.control {
                    let p = node.padding();
                    entry.surface.move_(control, p[0] as f64, p[1] as f64);
                    control.set_size_request(
                        (frame.width - p[0] - p[2]).max(0.).ceil() as i32,
                        (frame.height - p[1] - p[3]).max(0.).ceil() as i32,
                    );
                }
                if let Some(sidebar) = &entry.sidebar {
                    // The shared layout reserves the pane as leading padding.
                    let pane = node.padding()[0];
                    sidebar.set_size_request(
                        (pane - 12.).max(0.).floor() as i32,
                        (frame.height - 16.).max(0.).floor() as i32,
                    );
                }
                entry.frame = Some(*frame);
            }
            if let Some(scroll) = &entry.scroll {
                let horizontal = node.scroll_axis == 1;
                scroll.set_policy(
                    if horizontal {
                        gtk::PolicyType::Automatic
                    } else {
                        gtk::PolicyType::Never
                    },
                    if horizontal {
                        gtk::PolicyType::Never
                    } else {
                        gtk::PolicyType::Automatic
                    },
                );
                scroll.set_size_request(frame.width.ceil() as i32, frame.height.ceil() as i32);
                let extent = node.children.iter().try_fold(
                    (frame.width, frame.height),
                    |(w, h), child| {
                        let f = engine.frame(*child)?;
                        Ok::<_, Error>((w.max(f.x + f.width), h.max(f.y + f.height)))
                    },
                )?;
                entry.content.set_size_request(
                    (if horizontal { extent.0 } else { frame.width }).ceil() as i32,
                    (if horizontal { frame.height } else { extent.1 }).ceil() as i32,
                );
            }
            if let Some(binding) = &entry.scroll_binding {
                let extent = node.children.iter().try_fold(0f32, |max, child| {
                    let f = engine.frame(*child)?;
                    Ok::<_, Error>(max.max(if node.scroll_axis == 1 {
                        f.x + f.width
                    } else {
                        f.y + f.height
                    }))
                })?;
                binding.configure(
                    node,
                    extent as f64,
                    if node.scroll_axis == 1 {
                        frame.width
                    } else {
                        frame.height
                    } as f64,
                );
            }
            if node.kind == Kind::TextField
                && node.control.focus_revision > 0
                && entry
                    .applied
                    .as_ref()
                    .is_none_or(|old| old.control.focus_revision != node.control.focus_revision)
            {
                if node.control.focus_requested {
                    entry.control.as_ref().unwrap().grab_focus();
                } else if let Some(window) = entry.surface.root().and_downcast::<gtk::Window>() {
                    gtk::prelude::GtkWindowExt::set_focus(&window, None::<&gtk::Widget>);
                }
            }
            entry.applied = Some(node.clone());
        }
        if nodes.contains_key(&engine.root()) {
            if let Some(settings) = gtk::Settings::default() {
                let c = engine.window_background();
                if c[3] == 255 {
                    settings.set_gtk_application_prefer_dark_theme(
                        c[0] as u32 + c[1] as u32 + (c[2] as u32) < 384,
                    );
                }
            }
        }
        for entry in self.entries.values() {
            entry.suppress.set(false);
            if let Some(binding) = &entry.scroll_binding {
                binding.report();
            }
        }
        self.sync_navigation(engine);
        Ok(())
    }
}
impl Presenter for Registry {
    fn present(&mut self, engine: &mut Engine) -> Result<()> {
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
fn schedule_frames(host: &gtk::Fixed, pump: impl FnMut(bool) + 'static) -> impl FnOnce() {
    let pump = std::rc::Rc::new(RefCell::new(pump));
    let last_frame = std::rc::Rc::new(Cell::new(std::time::Instant::now()));
    let frame_pump = pump.clone();
    let frame_time = last_frame.clone();
    let callback = host.add_tick_callback(move |_, _| {
        frame_time.set(std::time::Instant::now());
        (frame_pump.borrow_mut())(true);
        glib::ControlFlow::Continue
    });
    // GTK pauses the frame clock for invisible windows. Async work still needs a pump.
    let timer = glib::timeout_add_local(std::time::Duration::from_millis(100), move || {
        if last_frame.get().elapsed() >= std::time::Duration::from_millis(100) {
            (pump.borrow_mut())(false);
        }
        glib::ControlFlow::Continue
    });
    move || {
        callback.remove();
        timer.remove();
    }
}

#[cfg(feature = "dev-host")]
pub fn run_preview(smoke: bool) {
    use crate::dev_host;
    gtk::init().expect("GTK initialization failed: run inside an X11 or Wayland desktop session");
    let host = gtk::Fixed::new();
    host.set_hexpand(true);
    host.set_vexpand(true);
    let viewport = gtk::Overlay::new();
    viewport.add_overlay(&host);
    viewport.set_measure_overlay(&host, false);
    viewport.set_clip_overlay(&host, true);
    let window = gtk::Window::builder()
        .title("DotNative Preview — Linux")
        .default_width(640)
        .default_height(720)
        .child(&viewport)
        .build();
    crate::initialize(Box::new(NativeMeasurer::default())).expect("initialize engine");
    // GTK follows the POSIX locale environment; report it for the managed side.
    crate::locale::publish_from_environment(|key| std::env::var(key).ok());
    REGISTRY.with(|r| {
        *r.borrow_mut() = Some(Registry {
            navigation: HashMap::new(),
            host: host.clone(),
            entries: HashMap::new(),
        })
    });
    super::register_plugins(window.as_ptr().cast());
    let keys = gtk::EventControllerKey::new();
    keys.connect_key_pressed(|_, key, _, modifiers| {
        if key == gtk::gdk::Key::Left && modifiers.contains(gtk::gdk::ModifierType::ALT_MASK) {
            let header = REGISTRY.with(|r| {
                r.borrow().as_ref().and_then(|r| {
                    r.entries
                        .iter()
                        .find(|(_, e)| {
                            e.applied.as_ref().is_some_and(|n| {
                                n.kind == Kind::NavigationHeader
                                    && n.header.can_pop
                                    && e.surface.is_visible()
                            })
                        })
                        .map(|(id, _)| *id)
                })
            });
            if let Some(id) = header {
                crate::events::emit(id, 3, -1., String::new());
                return glib::Propagation::Stop;
            }
        }
        glib::Propagation::Proceed
    });
    window.add_controller(keys);
    let main_loop = glib::MainLoop::new(None, false);
    let closing = main_loop.clone();
    window.connect_close_request(move |_| {
        if !smoke {
            super::require(dev_host::dotnative_app_stop());
        }
        closing.quit();
        glib::Propagation::Proceed
    });
    window.present();
    let stop_frames: Box<dyn FnOnce()>;
    let smoke_frames = std::rc::Rc::new(Cell::new((0u32, 0u32)));
    if smoke {
        radio_smoke::run();
        virtual_list_smoke::run();
        let frames = smoke_frames.clone();
        stop_frames = Box::new(schedule_frames(&host, move |display| {
            let (visible, hidden) = frames.get();
            frames.set((visible + u32::from(display), hidden + u32::from(!display)));
        }));
        flush(&super::smoke_commands()).expect("desktop smoke flush");
        super::verify_unsupported_batch_is_atomic(flush);
        let mut themed_header =
            crate::ENGINE.with(|e| e.borrow().as_ref().unwrap().node(2).unwrap().clone());
        themed_header.text = "Theme header".into();
        themed_header.header.visible = true;
        themed_header.header.can_pop = true;
        themed_header.header.back_visible = true;
        themed_header.header.actions = vec!["Action".into()];
        for dark in [true, false, true, false] {
            let ink = if dark { 255 } else { 0 };
            themed_header.style.foreground = [ink, ink, ink, 255];
            let bar = header(&themed_header, 0);
            fn check_ink(widget: &gtk::Widget, ink: u8) {
                #[allow(deprecated)]
                let color = widget.style_context().color();
                assert!(
                    (color.red() - ink as f32 / 255.).abs() < 0.01,
                    "GTK header theme ink"
                );
                assert!(color.alpha() > 0.99, "GTK header invisible ink");
                let mut child = widget.first_child();
                while let Some(current) = child {
                    check_ink(&current, ink);
                    child = current.next_sibling();
                }
            }
            check_ink(bar.upcast_ref(), ink);
        }
        println!("PASS GTK explicit header theme colors cover title, actions and back icon");
        assert_eq!(
            viewport.measure(gtk::Orientation::Vertical, -1).0,
            0,
            "Absolute layout must not lock the window to its previous viewport height"
        );
        println!("PASS GTK viewport can shrink independently of absolute child frames");
        // Original variable fixture verifies registration and real Pango shaping.
        let mut font_node =
            crate::ENGINE.with(|e| e.borrow().as_ref().unwrap().node(2).unwrap().clone());
        font_node.font_asset = Some(
            crate::font_assets::FontAsset::new(
                "DotNativeTest",
                include_bytes!("../../../tests/fixtures/DotNativeTest.ttf"),
            )
            .unwrap(),
        );
        font_node.typography.family = std::sync::Arc::from("DotNativeTest");
        font_node.text = std::sync::Arc::from("AAAA");
        super::font_assets_linux::register(&font_node).expect("font registration");
        let text = gtk::Label::new(None);
        text.set_text(&font_node.text);
        text.set_attributes(Some(&attributes(&font_node)));
        let narrow = text.layout().pixel_size().0;
        font_node.font_axes = std::sync::Arc::from([(*b"wdth", 200.)]);
        text.set_attributes(Some(&attributes(&font_node)));
        let wide = text.layout().pixel_size().0;
        assert!(
            wide > narrow * 3 / 2,
            "variable font must change native measurement: {narrow} -> {wide}"
        );
        font_node.font_axes = std::sync::Arc::from([]);
        text.set_attributes(Some(&attributes(&font_node)));
        assert_eq!(text.layout().pixel_size().0, narrow);
        font_node.font_asset = Some(
            crate::font_assets::FontAsset::new(
                "DotNativeTest",
                include_bytes!("../../../tests/fixtures/DotNativeTest-Bold.ttf"),
            )
            .unwrap(),
        );
        super::font_assets_linux::register(&font_node).expect("bold face registration");
        font_node.typography.weight = 700;
        text.set_attributes(Some(&attributes(&font_node)));
        assert!(text.layout().pixel_size().0 > narrow * 14 / 10);
        font_node.typography.weight = 400;
        text.set_attributes(Some(&attributes(&font_node)));
        assert_eq!(text.layout().pixel_size().0, narrow);
        println!("PASS GTK font family faces, variable width shaping and reset");
        for styled in [true, false] {
            flush(&super::smoke_styles(styled)).expect("native style apply/reset");
            REGISTRY.with(|registry| {
                let registry = registry.borrow();
                assert_eq!(
                    registry.as_ref().unwrap().entries[&3]
                        .control
                        .as_ref()
                        .unwrap()
                        .is_sensitive(),
                    !styled
                );
                let entry = &registry.as_ref().unwrap().entries[&2];
                assert_eq!(
                    entry.surface.imp().decoration.get().corners.is_some(),
                    styled
                );
                assert_eq!(
                    entry.surface.imp().decoration.get().borders[0].is_some(),
                    styled
                );
                assert!((entry.surface.opacity() - if styled { 0.6 } else { 1. }).abs() < 0.01);
                let label = entry
                    .control
                    .as_ref()
                    .unwrap()
                    .downcast_ref::<gtk::Label>()
                    .unwrap();
                assert_eq!(
                    registry.as_ref().unwrap().entries[&1]
                        .surface
                        .imp()
                        .gradient
                        .borrow()
                        .is_some(),
                    styled
                );
                assert_eq!(
                    registry.as_ref().unwrap().entries[&1]
                        .content
                        .last_child()
                        .as_ref(),
                    Some(
                        registry.as_ref().unwrap().entries[&if styled { 2 } else { 3 }]
                            .surface
                            .upcast_ref()
                    )
                );
                assert_eq!(label.lines(), if styled { 2 } else { -1 });
                assert_eq!(label.xalign(), if styled { 0.5 } else { 0. });
            });
        }
        println!("PASS GTK native opacity, typography, gradient reset and identity");
        let text_height = || {
            REGISTRY.with(|r| {
                r.borrow().as_ref().unwrap().entries[&2]
                    .control
                    .as_ref()
                    .unwrap()
                    .measure(gtk::Orientation::Vertical, -1)
                    .1
            })
        };
        let plain_height = text_height();
        flush(&super::smoke_rich(true)).expect("rich text apply");
        assert!(
            text_height() > plain_height,
            "rich font participates in native measurement"
        );
        flush(&super::smoke_rich(false)).expect("rich text reset");
        assert_eq!(text_height(), plain_height);
        println!("PASS GTK rich text native measurement and reset");
        let button = REGISTRY.with(|r| {
            r.borrow().as_ref().unwrap().entries[&3]
                .control
                .clone()
                .unwrap()
                .downcast::<gtk::Button>()
                .unwrap()
        });
        let mut event = [0u8; 64];
        while crate::events::dotnative_poll_click() != 0 {}
        button.set_state_flags(gtk::StateFlags::ACTIVE, false);
        assert_eq!(
            unsafe { crate::events::dotnative_poll_event(event.as_mut_ptr(), event.len()) },
            16
        );
        assert_eq!(u32::from_le_bytes(event[4..8].try_into().unwrap()), 7);
        assert_eq!(f32::from_le_bytes(event[8..12].try_into().unwrap()), 1.);
        button.unset_state_flags(gtk::StateFlags::ACTIVE);
        assert_eq!(
            unsafe { crate::events::dotnative_poll_event(event.as_mut_ptr(), event.len()) },
            16
        );
        assert_eq!(f32::from_le_bytes(event[8..12].try_into().unwrap()), 0.);
        println!("PASS GTK native button pressed state events and disabled reset");
        let constrained = NativeMeasurer::default()
            .measure(
                &crate::ENGINE.with(|e| e.borrow().as_ref().unwrap().node(3).unwrap().clone()),
                Size {
                    width: Some(-12.),
                    height: Some(-4.),
                },
                Size {
                    width: AvailableSpace::Definite(0.),
                    height: AvailableSpace::Definite(0.),
                },
            )
            .expect("GTK measurement with exhausted content space");
        assert_eq!(
            constrained,
            Size {
                width: 0.,
                height: 0.
            }
        );
        println!("PASS GTK exhausted content space is clamped before native measurement");
        // A flat GtkButton still has hover/active theme fills unless explicitly
        // reset. Only the DotNative surface should paint those backgrounds.
        let button_node =
            crate::ENGINE.with(|e| e.borrow().as_ref().unwrap().node(3).unwrap().clone());
        let custom = native_control(&button_node, 0, Rc::new(Cell::new(true)))
            .unwrap()
            .unwrap();
        for state in [gtk::StateFlags::PRELIGHT, gtk::StateFlags::ACTIVE] {
            custom.set_state_flags(state, true);
            let snapshot = gtk::Snapshot::new();
            #[allow(deprecated)]
            snapshot.render_background(&custom.style_context(), 0., 0., 100., 40.);
            assert!(
                snapshot.to_node().is_none(),
                "GTK painted a second button background"
            );
        }
        println!("PASS GTK button hover/pressed background belongs to DotNative");
        button.emit_clicked();
        assert_eq!(crate::events::dotnative_poll_click(), 3);
        flush(&super::smoke_commands_update()).expect("desktop smoke update");
        REGISTRY.with(|r| {
            let r = r.borrow();
            let r = r.as_ref().unwrap();
            assert_eq!(
                r.entries[&2]
                    .control
                    .clone()
                    .unwrap()
                    .downcast::<gtk::Label>()
                    .unwrap()
                    .text(),
                "Count: 1"
            );
            assert!(!r.entries.contains_key(&3));
        });
        let renderer = gtk::gsk::CairoRenderer::new();
        renderer
            .realize(window.surface().as_ref())
            .expect("smoke renderer");
        let mut retained = None;
        for (index, (fit, tint)) in [
            (0u8, false),
            (1, false),
            (2, false),
            (3, false),
            (4, false),
            (0, true),
            (0, false),
        ]
        .into_iter()
        .enumerate()
        {
            flush(&super::smoke_image(index == 0, fit, tint)).expect("image style apply/reset");
            REGISTRY.with(|r| {
                let r = r.borrow();
                let entry = &r.as_ref().unwrap().entries[&4];
                assert_eq!(
                    r.as_ref().unwrap().entries[&1]
                        .surface
                        .imp()
                        .background_image
                        .borrow()
                        .is_some(),
                    tint
                );
                if let Some(old) = &retained {
                    assert_eq!(old, &entry.surface);
                } else {
                    retained = Some(entry.surface.clone());
                }
                assert!(entry.surface.imp().image.borrow().is_some());
                entry.surface.allocate(64, 64, -1, None);
                let snapshot = gtk::Snapshot::new();
                entry.surface.imp().snapshot(&snapshot);
                let node = snapshot.to_node().expect("image snapshot");
                let texture = renderer
                    .render_texture(&node, Some(&gtk::graphene::Rect::new(0., 0., 64., 64.)));
                let mut pixels = vec![0u8; 64 * 64 * 4];
                texture.download(&mut pixels, 64 * 4);
                let pixel = |x: usize, y: usize| {
                    u32::from_ne_bytes(
                        pixels[(y * 64 + x) * 4..(y * 64 + x) * 4 + 4]
                            .try_into()
                            .unwrap(),
                    )
                };
                let alpha = pixel(8, 8) >> 24;
                assert_eq!(alpha > 200, fit == 1 || fit == 2, "fit clipping {fit}");
                if fit == 0 {
                    let left = pixel(16, 32);
                    let right = pixel(48, 32);
                    if tint {
                        assert!(
                            (left >> 24).abs_diff(128) < 3 && ((left >> 8) & 255).abs_diff(128) < 3,
                            "opaque source tint: {left:x}"
                        );
                        assert!(
                            (right >> 24).abs_diff(64) < 3 && ((right >> 8) & 255).abs_diff(64) < 3,
                            "alpha mask tint: {right:x}"
                        );
                    } else {
                        assert_eq!(left, 0xffff0000);
                        assert!(
                            (right >> 24).abs_diff(128) < 3 && (right & 255).abs_diff(128) < 3,
                            "original colors: {right:x}"
                        );
                    }
                }
            });
        }
        // Render the actual native border painter, including transparent dash gaps.
        for style in 0..=2 {
            let decoration = crate::protocol::BoxDecoration {
                corners: Some([20., 0., 0., 0.]),
                borders: [Some(crate::protocol::BorderSide {
                    width: 4.,
                    color: [255, 0, 0, 255],
                    style,
                }); 4],
            };
            let geometry =
                crate::box_geometry::BoxGeometry::styles(decoration, 0., 0., [0; 4], 64., 64.);
            let snapshot = gtk::Snapshot::new();
            let bounds = gtk::graphene::Rect::new(0., 0., 64., 64.);
            draw_borders(&snapshot, &bounds, &geometry);
            let texture = renderer.render_texture(snapshot.to_node().unwrap(), Some(&bounds));
            let mut pixels = vec![0u8; 64 * 64 * 4];
            texture.download(&mut pixels, 64 * 4);
            let alpha = |x: usize, y: usize| pixels[(y * 64 + x) * 4 + 3];
            assert_eq!(alpha(0, 0), 0, "rounded corner");
            assert_eq!(alpha(32, 32), 0, "hollow border");
            let painted = (24..60).filter(|&x| alpha(x, 2) > 200).count();
            if style == 0 {
                assert_eq!(painted, 36);
                assert!(alpha(62, 62) > 200);
            } else {
                assert!(painted > 0 && painted < 36, "dash gaps {style}: {painted}");
            }
        }
        println!("PASS GTK asymmetric rounded border, solid/dashed/dotted rendered pixels");
        renderer.unrealize();
        println!("PASS GTK image fit/tint rendered pixels, background reset, stable identity and sibling z-order");
        for kind in [
            Kind::RadioButton,
            Kind::Switch,
            Kind::Slider,
            Kind::TextField,
        ] {
            let mut node = crate::ENGINE
                .with(|engine| engine.borrow().as_ref().unwrap().node(2).unwrap().clone());
            node.kind = kind;
            let control = native_control(&node, 900, Rc::new(Cell::new(false)))
                .unwrap()
                .unwrap();
            host.put(&control, 0., 0.);
            gtk::prelude::GtkWindowExt::set_focus(&window, None::<&gtk::Widget>);
            while crate::events::dotnative_poll_click() != 0 {}
            assert!(control.grab_focus());
            super::expect_state(900, 4, 1.);
            gtk::prelude::GtkWindowExt::set_focus(&window, None::<&gtk::Widget>);
            super::expect_state(900, 4, 0.);
            let controllers = control.observe_controllers();
            let motion = (0..controllers.n_items())
                .find_map(|i| {
                    controllers
                        .item(i)
                        .unwrap()
                        .downcast::<gtk::EventControllerMotion>()
                        .ok()
                })
                .expect("hover controller");
            motion.emit_by_name::<()>("enter", &[&0f64, &0f64]);
            super::expect_state(900, 8, 1.);
            motion.emit_by_name::<()>("leave", &[]);
            super::expect_state(900, 8, 0.);
            if kind == Kind::RadioButton {
                let click = (0..controllers.n_items())
                    .find_map(|i| {
                        controllers
                            .item(i)
                            .unwrap()
                            .downcast::<gtk::GestureClick>()
                            .ok()
                            .filter(|c| c.name().as_deref() == Some("dotnative-radio-press"))
                    })
                    .unwrap();
                for end in ["released", "stopped", "cancel"] {
                    click.emit_by_name::<()>("pressed", &[&1i32, &0f64, &0f64]);
                    super::expect_state(900, 7, 1.);
                    if end == "released" {
                        click.emit_by_name::<()>(end, &[&1i32, &0f64, &0f64]);
                    } else if end == "cancel" {
                        click.emit_by_name::<()>(end, &[&None::<gtk::gdk::EventSequence>]);
                    } else {
                        click.emit_by_name::<()>(end, &[]);
                    }
                    super::expect_state(900, 7, 0.);
                }
                click.emit_by_name::<()>("pressed", &[&1i32, &0f64, &0f64]);
                super::expect_state(900, 7, 1.);
                control.set_sensitive(false);
                super::expect_state(900, 7, 0.);
                control.set_sensitive(true);
                let keys = (0..controllers.n_items())
                    .find_map(|i| {
                        controllers
                            .item(i)
                            .unwrap()
                            .downcast::<gtk::EventControllerKey>()
                            .ok()
                            .filter(|c| c.name().as_deref() == Some("dotnative-radio-key-press"))
                    })
                    .unwrap();
                let key = gtk::gdk::Key::space;
                let modifiers = gtk::gdk::ModifierType::empty();
                let consumed = keys.emit_by_name::<bool>("key-pressed", &[&key, &0u32, &modifiers]);
                assert!(
                    !consumed,
                    "state observer must not consume native activation"
                );
                super::expect_state(900, 7, 1.);
                keys.emit_by_name::<()>("key-released", &[&key, &0u32, &modifiers]);
                super::expect_state(900, 7, 0.);
            }
            host.remove(&control);
        }
        println!("PASS GTK control focus/hover and radio pressed/reset events");

        // Controlled text: stale managed echoes must not overwrite newer typing,
        // programmatic writes keep the caret, and options never reject a batch.
        let mut text_node =
            crate::ENGINE.with(|engine| engine.borrow().as_ref().unwrap().node(2).unwrap().clone());
        text_node.kind = Kind::TextField;
        text_node.text = std::sync::Arc::from("");
        let control = native_control(&text_node, 901, Rc::new(Cell::new(false)))
            .unwrap()
            .unwrap();
        host.put(&control, 0., 0.);
        let field = control.downcast_ref::<gtk::Entry>().unwrap();
        let mut caret = 0;
        for key in ["a", "b", "c"] {
            field.insert_text(key, &mut caret);
        }
        assert_eq!(field.text(), "abc");
        for stale in ["a", "ab", "abc"] {
            text_node.text = std::sync::Arc::from(stale);
            configure_control(&control, &text_node);
            assert_eq!(field.text(), "abc", "stale echo {stale} overwrote typing");
        }
        field.set_position(1);
        text_node.text = std::sync::Arc::from("xyzw");
        configure_control(&control, &text_node);
        assert_eq!(field.text(), "xyzw");
        assert_eq!(field.position(), 1, "programmatic write moved the caret");
        text_node.text_input.flags = 1;
        text_node.text_input.placeholder_color = Some([255, 0, 0, 255]);
        NativeMeasurer::default()
            .validate_style(&text_node)
            .expect("text input options must not reject");
        configure_control(&control, &text_node);
        assert!(!field.property::<bool>("visibility"));
        assert_eq!(field.input_purpose(), gtk::InputPurpose::Password);
        while crate::events::dotnative_poll_click() != 0 {}
        field.emit_activate();
        super::expect_state(901, 9, 0.);
        host.remove(&control);
        println!("PASS GTK text echo guard, caret preservation, password and submit");

        let mut tabs =
            crate::ENGINE.with(|engine| engine.borrow().as_ref().unwrap().node(2).unwrap().clone());
        tabs.kind = Kind::BottomNavigationBar;
        tabs.bottom_navigation = crate::protocol::BottomNavigation {
            selected: 0,
            items: vec![
                (0, "Home".into()),
                (1, "Search".into()),
                (9, "Other".into()),
            ],
        };
        let bar = native_control(&tabs, 902, Rc::new(Cell::new(false)))
            .unwrap()
            .unwrap();
        let second = bar
            .first_child()
            .and_then(|first| first.next_sibling())
            .and_downcast::<gtk::Button>()
            .unwrap();
        second.emit_clicked();
        super::expect_state(902, 3, 1.);
        let mut icon =
            crate::ENGINE.with(|engine| engine.borrow().as_ref().unwrap().node(2).unwrap().clone());
        icon.kind = Kind::Icon;
        icon.text = std::sync::Arc::from("not-an-icon");
        assert!(native_control(&icon, 0, Rc::new(Cell::new(true))).is_ok());
        println!("PASS GTK bottom navigation fallback and unknown icon placeholder");

        let end = main_loop.clone();
        glib::timeout_add_local_once(std::time::Duration::from_millis(150), move || end.quit());
    } else {
        // Keep the OS preference independent of the per-app GTK dark override.
        let system_theme = theme::SystemTheme::new();
        let mut previous_theme = 0;
        let mut previous = (0, 0);
        let mounted_host = host.clone();
        stop_frames = Box::new(schedule_frames(&host, move |_| {
            let host = &mounted_host;
            let theme = system_theme.current();
            if theme != previous_theme {
                super::require(dev_host::dotnative_app_system_theme(theme));
                previous_theme = theme;
            }
            if let Some(settings) = gtk::Settings::default() {
                let dpi = settings.gtk_xft_dpi();
                let scale = if dpi > 0 {
                    (dpi as f32 / (96. * 1024.)).clamp(0.5, 5.)
                } else {
                    1.
                };
                let contrast = settings
                    .gtk_theme_name()
                    .is_some_and(|name| name.to_ascii_lowercase().contains("highcontrast"));
                super::require(dev_host::dotnative_app_accessibility(
                    (!settings.is_gtk_enable_animations()) as i32,
                    scale,
                    contrast as i32,
                ));
            }
            let size = (host.width(), host.height());
            if size.0 > 0 && size.1 > 0 && size != previous {
                if previous == (0, 0) {
                    super::require(dev_host::dotnative_app_start(size.0 as f32, size.1 as f32));
                } else {
                    super::require(dev_host::dotnative_app_resize(size.0 as f32, size.1 as f32));
                }
                previous = size;
            }
            if previous != (0, 0) {
                super::require(dev_host::dotnative_app_tick());
            }
        }));
    }
    main_loop.run();
    if smoke {
        assert!(smoke_frames.get().0 > 0, "GTK frame clock did not tick");
        window.set_visible(false);
        let end = main_loop.clone();
        glib::timeout_add_local_once(std::time::Duration::from_millis(350), move || end.quit());
        main_loop.run();
        assert!(
            smoke_frames.get().1 > 0,
            "hidden window stopped async progress"
        );
    }
    stop_frames();
    if smoke {
        let stopped = smoke_frames.get();
        let end = main_loop.clone();
        glib::timeout_add_local_once(std::time::Duration::from_millis(150), move || end.quit());
        main_loop.run();
        assert_eq!(smoke_frames.get(), stopped, "callbacks survived shutdown");
        println!("PASS GTK display frames, hidden-window progress and callback cleanup");
    }
    window.destroy();
    REGISTRY.with(|r| r.borrow_mut().take());
    if smoke {
        println!("PASS GTK native create, measure, layout, click, update and delete");
    }
}

const IDENTITY_PROJECTION: [f32; 16] = [
    1., 0., 0., 0., 0., 1., 0., 0., 0., 0., 1., 0., 0., 0., 0., 1.,
];
