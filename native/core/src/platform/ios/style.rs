//! Layer styling: gradients, visual transforms, colors and the label/button
//! configuration shared by sync and measurement.
//! All calls below require the main thread, proven by `MainThreadMarker`.
use super::*;
use crate::platform::apple::visual;
pub(super) fn apply_visual(layer: &objc2_quartz_core::CALayer, node: &Node) {
    layer.setTransform(visual::apply_visual(layer, node));
}

/// Applies the validated Style decoded from SET_STYLE's 24-byte payload (4 bytes
/// are the node ID). Never reinterpret packed wire bytes as a Rust/ObjC struct.
/// Padding changes content placement only; Taffy already included it in the frame.
pub(super) fn apply_style(view: &UIView, style: Style) {
    let background = style.background;
    view.setBackgroundColor(Some(&color(background)));
    let layer = view.layer();
    layer.setCornerRadius(style.radius as CGFloat);
    layer.setMasksToBounds(true);
    view.setOpaque(false); // arbitrary alpha colors, including transparent resets
}
pub(super) fn configure_label(label: &UILabel, node: &Node) {
    label.setText(Some(&NSString::from_str(&node.text)));
    let font = styled_font(node);
    let foreground = color(node.style.foreground);
    // SAFETY: generated bindings flag potentially invalid nil. Both are non-nil,
    // valid retained UIKit objects; UILabel retains them as property values.
    unsafe {
        label.setFont(Some(&font));
        label.setTextColor(Some(&foreground));
    }
    label.setNumberOfLines(max_lines(node));
    label.setTextAlignment(text_alignment(node));
    label.setLineBreakMode(line_break(node));
    label.setAttributedText(Some(&attributed_text(node)));
}
#[allow(deprecated)] // Legacy custom button, deliberately no UIButtonConfiguration.
pub(super) fn configure_button(button: &UIButton, node: &Node, padding: [CGFloat; 4]) {
    let title = attributed_text(node);
    button.setAttributedTitle_forState(Some(&title), UIControlState::Normal);
    button.setTitleColor_forState(Some(&color(node.style.foreground)), UIControlState::Normal);
    if let Some(label) = button.titleLabel() {
        // SAFETY: non-nil UIFont with lifetime retained by the UILabel property.
        unsafe {
            label.setFont(Some(&styled_font(node)));
        }
        label.setNumberOfLines(max_lines(node));
        label.setTextAlignment(text_alignment(node));
        label.setLineBreakMode(line_break(node));
        label.setAttributedText(Some(&title));
    }
    // Only inset visible content. Measurement prototypes always use zero here,
    // so protocol padding is included exactly once in Taffy's measured box.
    button.setContentEdgeInsets(UIEdgeInsets {
        top: padding[1],
        left: padding[0],
        bottom: padding[3],
        right: padding[2],
    });
}
