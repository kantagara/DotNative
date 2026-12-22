//! Construction of the per-node GTK entry (surface, control, scroll, sidebar).
use super::surface::Surface;
use super::widgets::native_control;
use super::{accessibility, scroll, Entry};
use crate::{Kind, Node, Result};
use gtk::{glib, prelude::*};
use std::{cell::Cell, rc::Rc};

impl Entry {
    pub(super) fn set_radio_group(&mut self, anchor: &gtk::CheckButton) {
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

    pub(super) fn new(node: &Node, id: u32, suppress: Rc<Cell<bool>>) -> Result<Self> {
        let surface: Surface = match accessibility::map_role(node.semantics.role) {
            Some(role) => glib::Object::builder()
                .property("accessible-role", role)
                .build(),
            None => glib::Object::new(),
        };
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
            pan: None,
            context: None,
            reused: false,
            frame: None,
            parent: 0,
            hosted_type: String::new(),
            sidebar,
        })
    }
}
