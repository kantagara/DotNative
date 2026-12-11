//! Bottom navigation bar and desktop sidebar built from plain GTK buttons.
use super::widgets::icon_name;
use crate::Node;
use gtk::prelude::*;
use std::{cell::Cell, rc::Rc};

/// GTK has no tab bar control. A homogeneous row of flat buttons (icon over
/// label) is the closest native equivalent; the selected tab keeps its frame.
pub(super) fn bottom_navigation(node: &Node, id: u32, suppress: Rc<Cell<bool>>) -> gtk::Box {
    const ICONS: [&str; 5] = ["home", "search", "star", "person", "settings"];
    let bar = gtk::Box::new(gtk::Orientation::Horizontal, 0);
    bar.set_homogeneous(true);
    for (index, (icon, label)) in node.bottom_navigation.items.iter().enumerate() {
        let content = gtk::Box::new(gtk::Orientation::Vertical, 2);
        content.append(&gtk::Image::from_icon_name(icon_name(
            ICONS.get(*icon as usize).copied().unwrap_or(""),
        )));
        let text = gtk::Label::new(Some(&**label));
        text.set_ellipsize(gtk::pango::EllipsizeMode::End);
        content.append(&text);
        let button = gtk::Button::new();
        button.set_child(Some(&content));
        let selected = index == node.bottom_navigation.selected;
        button.set_has_frame(selected);
        button.set_opacity(if selected { 1. } else { 0.7 });
        button.update_state(&[gtk::accessible::State::Selected(Some(selected))]);
        let blocked = suppress.clone();
        button.connect_clicked(move |_| {
            if !blocked.get() {
                crate::events::emit(id, 3, index as f32, String::new());
            }
        });
        bar.append(&button);
    }
    bar
}

/// Native sidebar for DesktopNavigation: GTK has no NavigationView, so a
/// vertical box of buttons occupies the leading padding the shared layout
/// reserves (`ExpandedWidth + 1` open, 52 collapsed).
pub(super) fn desktop_sidebar(sidebar: &gtk::Box, node: &Node, id: u32, suppress: &Rc<Cell<bool>>) {
    while let Some(child) = sidebar.first_child() {
        sidebar.remove(&child);
    }
    let nav = &node.desktop_navigation;
    sidebar.set_sensitive(node.enabled);
    let toggle = gtk::Button::from_icon_name("open-menu-symbolic");
    toggle.set_has_frame(false);
    toggle.set_halign(gtk::Align::Start);
    toggle.set_tooltip_text(Some(&*nav.title));
    let blocked = suppress.clone();
    toggle.connect_clicked(move |_| {
        if !blocked.get() {
            crate::events::emit(id, 3, -1., String::new());
        }
    });
    sidebar.append(&toggle);
    if nav.open {
        let title = gtk::Label::new(Some(&*nav.title));
        title.set_xalign(0.);
        title.set_ellipsize(gtk::pango::EllipsizeMode::End);
        title.add_css_class("heading");
        sidebar.append(&title);
    }
    for (index, (label, icon)) in nav.items.iter().enumerate() {
        // AppKit symbol names do not apply here; other icon text is shown as is.
        let icon = if icon.starts_with("sf:") { "" } else { &**icon };
        let text = if nav.open {
            if icon.is_empty() {
                label.to_string()
            } else {
                format!("{icon}   {label}")
            }
        } else if icon.is_empty() {
            label.chars().next().map(String::from).unwrap_or_default()
        } else {
            icon.to_string()
        };
        let button = gtk::Button::with_label(&text);
        if let Some(child) = button.child().and_downcast::<gtk::Label>() {
            child.set_xalign(0.);
            child.set_ellipsize(gtk::pango::EllipsizeMode::End);
        }
        button.set_tooltip_text(Some(&**label));
        let selected = index as i32 == nav.selected;
        button.set_has_frame(selected);
        button.update_state(&[gtk::accessible::State::Selected(Some(selected))]);
        let blocked = suppress.clone();
        button.connect_clicked(move |_| {
            if !blocked.get() {
                crate::events::emit(id, 3, index as f32, String::new());
            }
        });
        sidebar.append(&button);
    }
}
