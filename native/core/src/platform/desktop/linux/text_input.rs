//! GtkEntry input purpose/hints, the text-echo guard key and placeholder styling.
use crate::Node;
use gtk::prelude::*;
use std::{cell::RefCell, rc::Rc};

pub(super) const TEXT_ECHO: &str = "dotnative-text-echo";
const PLACEHOLDER_CSS: &str = "dotnative-placeholder-css";
pub(super) type TextEchoRef = Rc<RefCell<crate::platform::text_echo::TextEcho>>;

/// Maps TextInputOptions to GTK input purpose/hints. Keyboard types are hints
/// for on-screen keyboards and input methods, never validation.
pub(super) fn configure_text_input(field: &gtk::Entry, node: &Node) {
    use gtk::{InputHints, InputPurpose};
    let input = node.text_input;
    let password = input.password();
    field.set_visibility(!password);
    field.set_input_purpose(if password || matches!(input.autofill, 2 | 3) {
        InputPurpose::Password
    } else {
        match (input.keyboard, input.autofill) {
            (1, _) | (_, 4) => InputPurpose::Email,
            (2, _) => InputPurpose::Digits,
            (3, _) => InputPurpose::Number,
            (4, _) => InputPurpose::Phone,
            (5, _) => InputPurpose::Url,
            (_, 5) => InputPurpose::Pin,
            _ => InputPurpose::FreeForm,
        }
    });
    let mut hints = match input.capitalization {
        1 => InputHints::UPPERCASE_SENTENCES,
        2 => InputHints::UPPERCASE_WORDS,
        3 => InputHints::UPPERCASE_CHARS,
        _ => InputHints::NONE,
    };
    hints |= if input.autocorrect() {
        InputHints::SPELLCHECK | InputHints::WORD_COMPLETION
    } else {
        InputHints::NO_SPELLCHECK
    };
    if password {
        hints |= InputHints::PRIVATE;
    }
    field.set_input_hints(hints);
    placeholder_color(field, input.placeholder_color);
}

fn find_css_node(widget: &gtk::Widget, name: &str) -> Option<gtk::Widget> {
    if widget.css_name() == name {
        return Some(widget.clone());
    }
    let mut child = widget.first_child();
    while let Some(current) = child {
        if let Some(found) = find_css_node(&current, name) {
            return Some(found);
        }
        child = current.next_sibling();
    }
    None
}

// GtkText owns its placeholder label. Style that label with one retained
// provider per field, reloaded in place when the color changes or resets.
fn placeholder_color(field: &gtk::Entry, color: Option<[u8; 4]>) {
    // SAFETY: PLACEHOLDER_CSS is only ever set to a CssProvider below.
    let existing = unsafe { field.data::<gtk::CssProvider>(PLACEHOLDER_CSS) }
        // SAFETY: the stored pointer is a CssProvider owned by `field`, alive for this call.
        .map(|provider| unsafe { provider.as_ref() }.clone());
    let provider = match (existing, color) {
        (Some(provider), _) => provider,
        (None, None) => return,
        (None, Some(_)) => {
            let provider = gtk::CssProvider::new();
            // SAFETY: PLACEHOLDER_CSS always holds a CssProvider (see the read above).
            unsafe { field.set_data(PLACEHOLDER_CSS, provider.clone()) };
            provider
        }
    };
    provider.load_from_data(&color.map_or(String::new(), |[r, g, b, a]| {
        format!("* {{ color: rgba({r}, {g}, {b}, {}); }}", a as f32 / 255.)
    }));
    if let Some(label) = find_css_node(field.upcast_ref(), "placeholder") {
        // SAFETY: the marker key only stores a bool.
        if unsafe { label.data::<bool>(PLACEHOLDER_CSS) }.is_none() {
            #[allow(deprecated)]
            label
                .style_context()
                .add_provider(&provider, gtk::STYLE_PROVIDER_PRIORITY_APPLICATION);
            // SAFETY: the marker key only stores a bool (see the read above).
            unsafe { label.set_data(PLACEHOLDER_CSS, true) };
        }
    }
}
