//! Creation of the native GTK control for a node, plus icons, images and headers.
use super::accessibility;
use super::bars::bottom_navigation;
use super::configure::configure_control;
use super::interaction::{attach_hover, attach_radio_pressed};
use super::text::{attributes, configure_label};
use super::text_input::{TextEchoRef, TEXT_ECHO};
use crate::engine::blobs::BlobCache;
use crate::{Kind, Node, Result};
use gtk::prelude::*;
use std::{cell::Cell, rc::Rc};

const MISSING_IMAGE: &str = "image-missing-symbolic";
pub(super) fn icon_name(name: &str) -> &'static str {
    match crate::platform::desktop::icon(name) {
        Some(&(_, icon, _)) => icon,
        None => {
            crate::platform::desktop::warn_once(
                "GTK: unknown icon name; rendering a placeholder icon",
            );
            MISSING_IMAGE
        }
    }
}
// Icons and undecodable bitmaps degrade to a placeholder (no texture is painted)
// instead of failing the whole presentation batch.
pub(super) fn image(node: &Node) -> Result<gtk::Image> {
    if node.kind == Kind::Icon {
        return Ok(gtk::Image::from_icon_name(icon_name(&node.text)));
    }
    // The engine interns payloads, so every node showing the same picture holds
    // one allocation: decode it to a texture once, not once per list row.
    thread_local! {
        static TEXTURES: std::cell::RefCell<BlobCache<gtk::gdk::Texture, 32>> =
            const { std::cell::RefCell::new(BlobCache::new()) };
    }
    let texture = TEXTURES.with(|cache| {
        cache.borrow_mut().get_or_decode(&node.image, |bytes| {
            let loader = gtk::gdk_pixbuf::PixbufLoader::new();
            loader
                .write(bytes)
                .and_then(|_| loader.close())
                .ok()
                .and_then(|_| loader.pixbuf())
                .map(|pixbuf| gtk::gdk::Texture::for_pixbuf(&pixbuf))
        })
    });
    Ok(match texture {
        Some(texture) => gtk::Image::from_paintable(Some(&texture)),
        None => {
            crate::platform::desktop::warn_once(
                "GTK: image data could not be decoded; rendering nothing",
            );
            gtk::Image::from_icon_name(MISSING_IMAGE)
        }
    })
}
pub(super) fn header(node: &Node, id: u32) -> gtk::HeaderBar {
    let bar = gtk::HeaderBar::new();
    bar.set_show_title_buttons(false);
    let title = gtk::Label::new(Some(&node.text));
    configure_label(&title, node);
    title.set_ellipsize(gtk::pango::EllipsizeMode::End);
    bar.set_title_widget(Some(&title));
    if node.header.can_pop && node.header.back_visible {
        let back = gtk::Button::from_icon_name("go-previous-symbolic");
        back.set_tooltip_text(Some("Back"));
        back.connect_clicked(move |_| crate::events::emit(id, 3, -1., String::new()));
        bar.pack_start(&back);
    }
    for (index, action) in node.header.actions.iter().enumerate() {
        let button = gtk::Button::with_label(action);
        if let Some(label) = button.child().and_downcast::<gtk::Label>() {
            label.set_attributes(Some(&attributes(node)));
        }
        button.connect_clicked(move |_| crate::events::emit(id, 3, index as f32, String::new()));
        if index < node.header.leading {
            bar.pack_start(&button);
        } else {
            bar.pack_end(&button);
        }
    }
    // HeaderBar and its buttons otherwise retain the OS theme's opaque fills,
    // which can disagree with the app's explicitly resolved foreground.
    let [r, g, b, a] = node.style.foreground;
    let palette = gtk::CssProvider::new();
    palette.load_from_data(&format!(
        "* {{ color: rgba({r}, {g}, {b}, {}); background: transparent; box-shadow: none; }}",
        a as f32 / 255.
    ));
    fn apply_palette(widget: &gtk::Widget, palette: &gtk::CssProvider) {
        #[allow(deprecated)]
        widget
            .style_context()
            .add_provider(palette, gtk::STYLE_PROVIDER_PRIORITY_APPLICATION);
        let mut child = widget.first_child();
        while let Some(current) = child {
            apply_palette(&current, palette);
            child = current.next_sibling();
        }
    }
    apply_palette(bar.upcast_ref(), &palette);
    bar.set_visible(node.header.visible);
    bar
}
pub(super) fn native_control(
    node: &Node,
    id: u32,
    suppress: Rc<Cell<bool>>,
) -> Result<Option<gtk::Widget>> {
    thread_local! {
        static BUTTON_RESET: gtk::CssProvider = {
            let reset = gtk::CssProvider::new();
            reset.load_from_data("button { background: transparent; box-shadow: none; }");
            reset
        };
    }
    let widget: gtk::Widget = match node.kind {
        Kind::Text | Kind::Button => {
            let label: gtk::Label = if node.kind == Kind::Text {
                accessibility::widget_with_role(node.semantics.role)
            } else {
                gtk::Label::new(None)
            };
            configure_label(&label, node);
            if node.kind == Kind::Text {
                label.set_yalign(0.);
                label.set_wrap_mode(gtk::pango::WrapMode::WordChar);
                label.upcast()
            } else {
                let button: gtk::Button = accessibility::widget_with_role(node.semantics.role);
                button.set_has_frame(false);
                // The enclosing Surface owns the background, border and state
                // styles. GTK's "flat" class still paints a theme hover fill.
                // Keep native focus outlines and input/accessibility behavior.
                BUTTON_RESET.with(|reset| {
                    #[allow(deprecated)]
                    button
                        .style_context()
                        .add_provider(reset, gtk::STYLE_PROVIDER_PRIORITY_APPLICATION);
                });
                button.set_child(Some(&label));
                button.connect_clicked(move |_| {
                    if !suppress.get() {
                        crate::events::enqueue(id);
                    }
                });
                button.upcast()
            }
        }
        Kind::TextField if node.text_input.multiline() => {
            super::text_input::multiline(node, id, suppress)
        }
        Kind::TextField => {
            let field: gtk::Entry = accessibility::widget_with_role(node.semantics.role);
            field.set_has_frame(false);
            let echo = TextEchoRef::default();
            // SAFETY: the key is private to this module and always stores TextEchoRef.
            unsafe { field.set_data(TEXT_ECHO, echo.clone()) };
            // GtkText reports IME preedit separately from the committed buffer.
            if let Some(text) = field.delegate().and_downcast::<gtk::Text>() {
                let composing = echo.clone();
                text.connect_local("preedit-changed", false, move |values| {
                    let preedit = values
                        .get(1)
                        .and_then(|value| value.get::<Option<String>>().ok())
                        .flatten()
                        .unwrap_or_default();
                    composing.borrow_mut().set_composing(!preedit.is_empty());
                    None
                });
            }
            let blocked = suppress.clone();
            field.connect_changed(move |field| {
                if !blocked.get() {
                    let text = field.text().to_string();
                    echo.borrow_mut().emitted(&text);
                    crate::events::emit(id, 2, 0., text);
                }
            });
            field.connect_activate(move |field| {
                if !suppress.get() {
                    crate::events::emit(id, 9, 0., field.text().to_string());
                }
            });
            field.upcast()
        }
        Kind::BottomNavigationBar => bottom_navigation(node, id, suppress).upcast(),
        Kind::Switch => {
            let toggle: gtk::Switch = accessibility::widget_with_role(node.semantics.role);
            toggle.connect_active_notify(move |toggle| {
                if !suppress.get() {
                    crate::events::emit(
                        id,
                        3,
                        if toggle.is_active() { 1. } else { 0. },
                        String::new(),
                    );
                }
            });
            toggle.upcast()
        }
        Kind::RadioButton => {
            let radio: gtk::CheckButton = accessibility::widget_with_role(node.semantics.role);
            let label = gtk::Label::new(None);
            configure_label(&label, node);
            radio.set_child(Some(&label));
            radio.connect_toggled(move |radio| {
                if !suppress.get() && radio.is_active() {
                    crate::events::emit(id, 3, 1., String::new());
                }
            });
            radio.upcast()
        }
        Kind::Slider => {
            let adjustment = gtk::Adjustment::new(0., 0., 1., 0.001, 0.1, 0.);
            let mut scale = gtk::Scale::builder()
                .orientation(gtk::Orientation::Horizontal)
                .adjustment(&adjustment)
                .draw_value(false);
            if let Some(role) = accessibility::map_role(node.semantics.role) {
                scale = scale.accessible_role(role);
            }
            let scale = scale.build();
            scale.connect_value_changed(move |scale| {
                if !suppress.get() {
                    crate::events::emit(id, 3, scale.value() as f32, String::new());
                }
            });
            scale.upcast()
        }
        Kind::Image | Kind::Icon => image(node)?.upcast(),
        Kind::NavigationHeader => header(node, id).upcast(),
        _ => return Ok(None),
    };
    if matches!(
        node.kind,
        Kind::Button | Kind::TextField | Kind::RadioButton | Kind::Switch | Kind::Slider
    ) {
        attach_hover(&widget, id);
    }
    if node.kind == Kind::Button {
        widget.connect_state_flags_changed(move |widget, old| {
            let pressed = widget.state_flags().contains(gtk::StateFlags::ACTIVE);
            if pressed != old.contains(gtk::StateFlags::ACTIVE) {
                crate::events::emit(id, 7, if pressed { 1. } else { 0. }, String::new());
            }
        });
    }
    if matches!(
        node.kind,
        Kind::Button | Kind::TextField | Kind::RadioButton | Kind::Switch | Kind::Slider
    ) {
        // Entry delegates focus to its internal text child. Track the whole control.
        let focus = gtk::EventControllerFocus::new();
        focus.connect_enter(move |_| crate::events::emit(id, 4, 1., String::new()));
        focus.connect_leave(move |_| crate::events::emit(id, 4, 0., String::new()));
        widget.add_controller(focus);
    }
    if node.kind == Kind::RadioButton {
        attach_radio_pressed(&widget, id);
    }
    configure_control(&widget, node);
    Ok(Some(widget))
}
