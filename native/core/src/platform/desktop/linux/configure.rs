//! Applies a node's state (text, values, enabled, line limits) to its GTK control.
use super::text::{attributes, configure_label};
use super::text_input::{configure_text_input, TextEchoRef, TEXT_ECHO};
use crate::{Kind, Node};
use gtk::prelude::*;

/// GTK honors `lines` only while ellipsizing. Wrap/Clip line limits measure the
/// first `max_lines` laid-out lines; the surface clips the remainder.
pub(super) fn line_limited(node: &Node) -> bool {
    node.kind == Kind::Text
        && node.typography.max_lines > 0
        && matches!(node.typography.overflow, 1 | 2)
}
pub(super) fn line_limited_height(widget: &gtk::Widget, node: &Node, width: i32) -> Option<i32> {
    let label = widget.downcast_ref::<gtk::Label>()?;
    let layout = label.create_pango_layout(Some(&node.text));
    layout.set_attributes(Some(&attributes(node)));
    layout.set_width(width.max(1) * gtk::pango::SCALE);
    layout.set_wrap(gtk::pango::WrapMode::WordChar);
    let lines = node.typography.max_lines;
    if layout.line_count() <= lines {
        return None;
    }
    let mut iter = layout.iter();
    for _ in 1..lines {
        if !iter.next_line() {
            return None;
        }
    }
    let (_, logical) = iter.line_extents();
    Some(((logical.y() + logical.height()) as f32 / gtk::pango::SCALE as f32).ceil() as i32)
}

pub(super) fn configure_control(widget: &gtk::Widget, node: &Node) {
    widget.set_sensitive(node.enabled);
    if let Some(label) = widget.downcast_ref::<gtk::Label>() {
        configure_label(label, node);
    }
    if let Some(button) = widget.downcast_ref::<gtk::Button>() {
        if let Some(label) = button.child().and_downcast::<gtk::Label>() {
            configure_label(&label, node);
        }
    }
    if let Some(view) = super::text_input::text_view(widget) {
        super::text_input::configure_multiline(&view, node);
    }
    if let Some(field) = widget.downcast_ref::<gtk::Entry>() {
        let current = field.text();
        // SAFETY: TEXT_ECHO is only ever set to a TextEchoRef in native_control.
        let apply = match unsafe { field.data::<TextEchoRef>(TEXT_ECHO) } {
            // SAFETY: `echo` points at the TextEchoRef stored under TEXT_ECHO and is
            // not outlived by `field`, which this block keeps borrowed.
            Some(echo) => unsafe { echo.as_ref() }
                .borrow_mut()
                .should_apply(current.as_str(), &node.text),
            None => current.as_str() != &*node.text,
        };
        if apply {
            // Preserve the caret/selection (character offsets) across the write.
            let (start, end) = field.selection_bounds().unwrap_or_else(|| {
                let caret = field.position();
                (caret, caret)
            });
            field.set_text(&node.text);
            let (start, end) = crate::platform::text_echo::clamp_selection(
                start,
                end,
                node.text.chars().count() as i32,
            );
            if start == end {
                field.set_position(start);
            } else {
                field.select_region(start, end);
            }
        }
        field.set_placeholder_text(Some(&node.control.placeholder));
        field.set_attributes(&attributes(node));
        configure_text_input(field, node);
    }
    if let Some(toggle) = widget.downcast_ref::<gtk::Switch>() {
        toggle.set_active(node.control.value != 0.);
    }
    if let Some(radio) = widget.downcast_ref::<gtk::CheckButton>() {
        if let Some(label) = radio.child().and_downcast::<gtk::Label>() {
            configure_label(&label, node);
        }
        radio.set_active(node.control.value != 0.);
    }
    if let Some(scale) = widget.downcast_ref::<gtk::Scale>() {
        scale.set_range(node.control.minimum as f64, node.control.maximum as f64);
        let step = (node.control.maximum - node.control.minimum) as f64 / 1000.;
        scale.set_increments(step, step * 10.);
        scale.set_value(node.control.value as f64);
    }
}
