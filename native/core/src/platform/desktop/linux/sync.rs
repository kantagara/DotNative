//! One presentation pass: reconcile the registry's GTK entries with the engine's
//! committed model, in the order rebind, create, rows, reparent, delete,
//! paint order, per-node configuration and layout, window theme, finish.
//! Each phase visits the ids named by `incremental::Visit` (every node on a
//! full delta, otherwise the delta plus the relatives its inputs depend on).
use super::bars::desktop_sidebar;
use super::configure::{configure_control, line_limited};
use super::widgets::{image, native_control};
use super::{Entry, Registry};
use crate::platform::row_recycling::Recycling;
use crate::{Engine, Error, Frame, Kind, Node, PresentDelta, Result};
use gtk::{prelude::*, subclass::prelude::*};
use std::{collections::HashSet, sync::Arc};

type Nodes = crate::ids::SharedIdMap<Arc<Node>>;
type Hierarchy = [(u32, u32, Frame)];

impl Registry {
    pub(super) fn sync(
        &mut self,
        engine: &Engine,
        delta: &PresentDelta,
        nodes: &Nodes,
        rec: &Recycling,
    ) -> Result<()> {
        let visit = self.visit(engine, delta, nodes)?;
        self.suppress.set(true);
        self.rebind_rows(engine, rec);
        self.create_entries(&visit.ids, nodes)?;
        self.sync_virtual_rows(engine, delta, nodes)?;
        self.reparent(&visit.ids);
        self.remove_obsolete(delta, nodes, &rec.parked_roots);
        self.order_children(engine, &visit.containers);
        self.sync_nodes(engine, &visit.ids, nodes)?;
        apply_window_theme(engine, nodes);
        if delta.full {
            self.scrolls = self
                .entries
                .iter()
                .filter(|(_, e)| e.scroll_binding.is_some())
                .map(|(id, _)| *id)
                .collect();
        }
        self.resume_events();
        self.sync_navigation(engine, delta);
        self.snapshot = nodes.clone();
        #[cfg(debug_assertions)]
        self.assert_consistent(engine, nodes);
        Ok(())
    }
    /// Destroys evicted parked views, then moves views to their new ids
    /// (virtual-list row recycling): a view comes from the live entries (its
    /// row left in this commit) or from the parked store (it left earlier).
    /// `rec` was planned once from the previous state by `present`.
    fn rebind_rows(&mut self, engine: &Engine, rec: &Recycling) {
        for id in &rec.evicted {
            if let Some(entry) = self.parked.remove(id) {
                // A descendant of a parked tree is still attached to its parent.
                if let Some(parent) = entry.surface.parent().and_downcast::<gtk::Fixed>() {
                    parent.remove(&entry.surface);
                }
            }
        }
        for (old, new) in &rec.transfers {
            let (old, new) = (*old, *new);
            let taken = match self.entries.remove(&old) {
                Some(entry) => Some(entry),
                None => self.parked.remove(&old),
            };
            if let Some(mut entry) = taken {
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
                if entry.scroll_binding.is_some() {
                    self.scrolls.remove(&old);
                    self.scrolls.insert(new);
                }
                entry.applied = None;
                entry.frame = None;
                // Images and icons are re-pointed at the new node's picture.
                entry.reused = true;
                self.entries.insert(new, entry);
                crate::events::rebind(old, new);
            }
        }
        // Bounded by the bindings (interactions, recycled and parked rows), not
        // the tree. A parked view keeps its binding for its later `rebind`.
        crate::events::retain_bindings(|id| engine.node(id).is_some() || self.pool.holds(id));
    }
    fn create_entries(&mut self, hierarchy: &Hierarchy, nodes: &Nodes) -> Result<()> {
        for (id, _, _) in hierarchy {
            if !self.entries.contains_key(id) {
                let entry = Entry::new(&nodes[id], *id, self.suppress.clone())?;
                if entry.scroll_binding.is_some() {
                    self.scrolls.insert(*id);
                }
                self.entries.insert(*id, entry);
            }
        }
        Ok(())
    }
    /// Syncs the cell pools of virtual lists and records the host of every row
    /// in `row_hosts`. Only lists whose list or document node changed resync
    /// their pool; a row that merely moved is repositioned in its cell.
    fn sync_virtual_rows(
        &mut self,
        engine: &Engine,
        delta: &PresentDelta,
        nodes: &Nodes,
    ) -> Result<()> {
        if delta.full {
            self.row_hosts.clear();
        }
        let lists: Vec<u32> = self.lists.iter().copied().collect();
        for list_id in lists {
            let document = nodes[&list_id].children[0];
            let dirty = delta.full
                || [list_id, document]
                    .iter()
                    .any(|id| delta.created.contains(id) || delta.changed.contains(id));
            if !dirty {
                continue;
            }
            let rows = &nodes[&document].children;
            if !delta.full {
                // Rows the previous document listed and this one does not.
                let kept: HashSet<u32> = rows.iter().copied().collect();
                let previous_document = self
                    .snapshot
                    .get(&list_id)
                    .and_then(|list| list.children.first())
                    .and_then(|id| self.snapshot.get(id));
                for row in previous_document.iter().flat_map(|d| d.children.iter()) {
                    if !kept.contains(row) {
                        self.row_hosts.remove(row);
                    }
                }
            }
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
                let cell = entry.cells.get(*id).clone();
                place_row_cell(&entry.content, &cell, engine.frame(*id)?);
                self.row_hosts.insert(*id, cell);
            }
        }
        // Rows of a clean document whose frame changed.
        for id in &delta.moved {
            if let Some(cell) = self.row_hosts.get(id) {
                let content = &self.entries[&engine.parent(*id).unwrap()].content;
                place_row_cell(content, cell, engine.frame(*id)?);
            }
        }
        Ok(())
    }
    fn reparent(&mut self, hierarchy: &Hierarchy) {
        // Reparent survivors before removing obsolete ancestors. Keyed controls
        // keep their GTK object, focus, selection and scroll adjustments.
        for (id, parent, _) in hierarchy {
            let destination = if let Some(cell) = self.row_hosts.get(id) {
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
    }
    fn remove_obsolete(&mut self, delta: &PresentDelta, nodes: &Nodes, parked_roots: &[u32]) {
        // Recycled rows already left `entries` under their old id in `rebind_rows`.
        let gone: Vec<u32> = if delta.full {
            self.entries
                .keys()
                .filter(|id| !nodes.contains_key(*id))
                .copied()
                .collect()
        } else {
            delta.removed.iter().copied().collect()
        };
        for id in gone {
            self.row_hosts.remove(&id);
            self.scrolls.remove(&id);
            if let Some(entry) = self.entries.remove(&id) {
                if self.pool.holds(id) {
                    // Parked: the view stays alive, the root out of every
                    // hierarchy (its cell was unbound in `sync_virtual_rows`);
                    // a descendant stays attached inside its parent.
                    if parked_roots.contains(&id) {
                        if let Some(parent) = entry.surface.parent().and_downcast::<gtk::Fixed>() {
                            parent.remove(&entry.surface);
                        }
                    }
                    self.parked.insert(id, entry);
                } else if let Some(parent) = entry.surface.parent().and_downcast::<gtk::Fixed>() {
                    parent.remove(&entry.surface);
                }
            }
        }
    }
    /// Restores paint order and radio groups among each container's children.
    fn order_children(&mut self, engine: &Engine, containers: &[u32]) {
        for id in containers {
            let Some(node) = engine.node(*id) else {
                continue;
            };
            if node.kind.is_container() {
                let mut previous: Option<gtk::Widget> = None;
                for child in &node.paint_children {
                    let view: gtk::Widget = self
                        .row_hosts
                        .get(child)
                        .map(|v| v.clone().upcast())
                        .unwrap_or_else(|| self.entries[child].surface.clone().upcast());
                    view.insert_after(&self.entries[id].content, previous.as_ref());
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
    }
    fn sync_nodes(&mut self, engine: &Engine, hierarchy: &Hierarchy, nodes: &Nodes) -> Result<()> {
        for (id, parent, logical_frame) in hierarchy {
            let mut local_frame = *logical_frame;
            let row_host = self.row_hosts.get(id).cloned();
            if row_host.is_some() {
                local_frame.x = 0.;
                local_frame.y = 0.;
            }
            let frame = &local_frame;
            let node = &nodes[id];
            let destination = if let Some(cell) = row_host {
                cell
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
            configure_node(entry, id, node, changed)?;
            place_node(entry, &destination, node, frame, changed);
            layout_scroll(entry, engine, node, frame)?;
            request_focus(entry, node);
            entry.applied = Some(node.clone());
        }
        Ok(())
    }
    /// Re-enables events. Scroll views are reported wherever they are: GTK can
    /// move an ancestor's adjustment synchronously (focus scrolling), and the
    /// binding drops repeats of what it last reported.
    fn resume_events(&self) {
        self.suppress.set(false);
        for id in &self.scrolls {
            if let Some(binding) = self.entries.get(id).and_then(|e| e.scroll_binding.as_ref()) {
                binding.report();
            }
        }
    }
}
/// Positions a virtual-list row cell inside its document's content.
fn place_row_cell(content: &gtk::Fixed, cell: &gtk::Fixed, f: Frame) {
    if cell.parent().is_none() {
        content.put(cell, 0., 0.);
    }
    content.move_(cell, f.x as f64, f.y as f64);
    cell.set_size_request(f.width.ceil() as i32, f.height.ceil() as i32);
}
/// Applies the changed node's style, content and control to its entry.
fn configure_node(entry: &mut Entry, id: &u32, node: &Arc<Node>, changed: bool) -> Result<()> {
    // A transferred view is configured as a fresh one (`applied` is empty).
    let reused = std::mem::take(&mut entry.reused);
    if changed {
        entry.surface.imp().style.set(node.style);
        super::interaction::bind_context(&mut entry.context, entry.surface.upcast_ref(), *id, node);
        super::interaction::bind_pan(&mut entry.pan, entry.surface.upcast_ref(), *id, node);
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
            *entry.surface.imp().background_image.borrow_mut() = if node.background_image.is_empty()
            {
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
                crate::platform_view::detach(*id, &entry.hosted_type, control.as_ptr().cast());
                entry.surface.remove(&control);
            }
            entry.hosted_type = node.platform_view.to_string();
            entry.control = crate::platform_view::create(*id, node.platform_view.as_ref()).map(
                // SAFETY: the platform-view factory contract on GTK returns an owned
                // (full) reference to a GtkWidget; `from_glib_full` takes it over.
                |pointer| unsafe {
                    use gtk::glib::translate::FromGlibPtrFull;
                    gtk::Widget::from_glib_full(pointer.as_ptr().cast())
                },
            );
            if let Some(control) = &entry.control {
                entry.surface.put(control, 0., 0.);
            }
        }
        if let Some(sidebar) = &entry.sidebar {
            if entry.applied.as_ref().is_none_or(|old| {
                old.desktop_navigation != node.desktop_navigation || old.enabled != node.enabled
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
                && !reused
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
        } else if reused && matches!(node.kind, Kind::Image | Kind::Icon) {
            // Keep the control (and the accessibility state on it); show the
            // new picture, never the previous row's.
            if let Some(control) = entry
                .control
                .as_ref()
                .and_then(|c| c.downcast_ref::<gtk::Image>())
            {
                set_picture(control, &image(node)?);
            }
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
    Ok(())
}
/// Makes `target` show what `fresh` (just built for the node) shows.
fn set_picture(target: &gtk::Image, fresh: &gtk::Image) {
    if let Some(paintable) = fresh.paintable() {
        target.set_paintable(Some(&paintable));
    } else if let Some(name) = fresh.icon_name() {
        target.set_icon_name(Some(&name));
    } else {
        target.clear();
    }
}
/// Places the entry's surface, control and sidebar for its frame.
fn place_node(
    entry: &mut Entry,
    destination: &gtk::Fixed,
    node: &Arc<Node>,
    frame: &Frame,
    changed: bool,
) {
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
            transform = transform.matrix(&gtk::graphene::Matrix::from_float(node.projection));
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
}
/// Sizes a scroll view's content and reports its extent to the scroll binding.
fn layout_scroll(entry: &Entry, engine: &Engine, node: &Arc<Node>, frame: &Frame) -> Result<()> {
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
        let extent =
            node.children
                .iter()
                .try_fold((frame.width, frame.height), |(w, h), child| {
                    let f = engine.frame(*child)?;
                    Ok::<_, Error>((w.max(f.x + f.width), h.max(f.y + f.height)))
                })?;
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
    Ok(())
}
fn composing(widget: &gtk::Widget) -> bool {
    use super::text_input::{TextEchoRef, TEXT_ECHO};
    // SAFETY: both GtkEntry and GtkTextView store TextEchoRef at this key
    // for their entire lifetime and we only read it within the widget borrow.
    unsafe {
        widget
            .data::<TextEchoRef>(TEXT_ECHO)
            .is_some_and(|echo| echo.as_ref().borrow().composing())
    }
}

/// Grants or drops keyboard focus when the managed side changed the focus request.
fn request_focus(entry: &Entry, node: &Arc<Node>) {
    if node.kind == Kind::TextField
        && node.control.focus_revision > 0
        && entry
            .applied
            .as_ref()
            .is_none_or(|old| old.control.focus_revision != node.control.focus_revision)
    {
        if node.control.focus_requested {
            let control = entry.control.as_ref().unwrap();
            if let Some(view) = super::text_input::text_view(control) {
                view.grab_focus();
                if node.control.minimum == -1.0 && !composing(view.upcast_ref()) {
                    let buffer = view.buffer();
                    let (first, last) = buffer.bounds();
                    let text = buffer.text(&first, &last, true);
                    if let Some((start, end)) =
                        crate::platform::text_echo::requested_selection(&node.control, &text, true)
                    {
                        let mut cursor =
                            buffer.iter_at_offset(i32::try_from(end).unwrap_or(i32::MAX));
                        buffer.select_range(
                            &cursor,
                            &buffer.iter_at_offset(i32::try_from(start).unwrap_or(i32::MAX)),
                        );
                        view.scroll_to_iter(&mut cursor, 0., false, 0., 0.);
                    }
                }
            } else {
                control.grab_focus();
                if let Some(entry) = control.downcast_ref::<gtk::Entry>() {
                    if node.control.minimum == -1.0 && !composing(control) {
                        if let Some((start, end)) = crate::platform::text_echo::requested_selection(
                            &node.control,
                            &entry.text(),
                            true,
                        ) {
                            entry.select_region(
                                i32::try_from(start).unwrap_or(i32::MAX),
                                i32::try_from(end).unwrap_or(i32::MAX),
                            );
                        }
                    }
                }
            }
        } else if let Some(window) = entry.surface.root().and_downcast::<gtk::Window>() {
            gtk::prelude::GtkWindowExt::set_focus(&window, None::<&gtk::Widget>);
        }
    }
}
fn apply_window_theme(engine: &Engine, nodes: &Nodes) {
    if nodes.contains_key(&engine.root()) {
        if let Some(settings) = gtk::Settings::default() {
            let c = engine.window_background();
            if c[3] == 255 {
                let dark = c[0] as u32 + c[1] as u32 + (c[2] as u32) < 384;
                // GTK 4.20 introduced an enum. Keep compatibility with GTK 4.8.
                const SCHEME: &str = "gtk-interface-color-scheme";
                if let Some(value) = settings
                    .find_property(SCHEME)
                    .and_then(|p| gtk::glib::EnumClass::with_type(p.value_type()))
                    .and_then(|e| e.to_value_by_nick(if dark { "dark" } else { "light" }))
                {
                    settings.set_property_from_value(SCHEME, &value);
                } else {
                    settings.set_gtk_application_prefer_dark_theme(dark);
                }
            }
        }
    }
}

const IDENTITY_PROJECTION: [f32; 16] = [
    1., 0., 0., 0., 0., 1., 0., 0., 0., 0., 1., 0., 0., 0., 0., 1.,
];

#[cfg(feature = "dev-host")]
pub(super) fn smoke_selection(host: &gtk::Fixed) {
    for flags in [0, 2] {
        let mut node = crate::session::ENGINE
            .with(|engine| engine.borrow().as_ref().unwrap().node(2).unwrap().clone());
        node.kind = Kind::TextField;
        node.text_input.flags = flags;
        node.text = "a😀b".into();
        node.control.focus_requested = true;
        node.control.focus_revision = 1;
        node.control.minimum = -1.;
        node.control.value = 1.;
        node.control.maximum = 3.;
        let mut entry =
            Entry::new(&node, 903, std::rc::Rc::new(std::cell::Cell::new(true))).unwrap();
        host.put(&entry.surface, 0., 0.);
        let control = entry.control.as_ref().unwrap().clone();
        let mut node = Arc::new(node);
        request_focus(&entry, &node);
        entry.applied = Some(node.clone());
        if let Some(view) = super::text_input::text_view(&control) {
            let buffer = view.buffer();
            let (start, end) = buffer.selection_bounds().expect("selected emoji");
            assert_eq!((start.offset(), end.offset()), (1, 2));
            buffer.place_cursor(&buffer.end_iter());
            request_focus(&entry, &node);
            assert_eq!(buffer.cursor_position(), 3);
        } else {
            let field = control.downcast_ref::<gtk::Entry>().unwrap();
            assert_eq!(field.selection_bounds(), Some((1, 2)));
            field.set_position(3);
            request_focus(&entry, &node);
            assert_eq!(field.position(), 3);
        }
        let next = Arc::make_mut(&mut node);
        next.control.focus_revision = 2;
        next.control.value = 2.;
        next.control.maximum = 2.;
        request_focus(&entry, &node);
        if let Some(view) = super::text_input::text_view(&control) {
            assert_eq!(view.buffer().cursor_position(), 1);
        } else {
            assert_eq!(control.downcast_ref::<gtk::Entry>().unwrap().position(), 1);
        }
        host.remove(&entry.surface);
    }
    println!(
        "PASS GTK entry and multiline UTF-16 selection, retained caret and surrogate boundary"
    );
}
