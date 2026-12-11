//! Layer styling: gradients, visual transforms, colors and the label/button
//! configuration shared by sync and measurement.
//! All calls below require the main thread, proven by `MainThreadMarker`.
use super::*;
pub(super) fn apply_gradient(parent: &objc2_quartz_core::CALayer, node: &Node) {
    use objc2_foundation::{NSArray, NSNumber};
    use objc2_quartz_core::{
        kCAGradientLayerAxial, kCAGradientLayerConic, kCAGradientLayerRadial, CAGradientLayer,
    };
    // CALayer hierarchy is confined to the UI thread; these are framework-owned decoration layers.
    let existing = unsafe { parent.sublayers() }.and_then(|layers| {
        layers.iter().find(|l| {
            l.name()
                .is_some_and(|name| name.to_string() == "DotNativeGradient")
        })
    });
    let Some(g) = &node.gradient else {
        if let Some(layer) = existing {
            layer.removeFromSuperlayer();
        }
        return;
    };
    let layer = existing
        .and_then(|layer| layer.downcast::<CAGradientLayer>().ok())
        .unwrap_or_else(|| {
            let layer = CAGradientLayer::new();
            layer.setName(Some(&NSString::from_str("DotNativeGradient")));
            parent.insertSublayer_atIndex(&layer, 0);
            layer
        });
    let bounds = parent.bounds();
    layer.setFrame(bounds);
    layer.setCornerRadius(node.style.radius as _);
    layer.setMasksToBounds(true);
    crate::platform::apple::box_layers::clip(&layer, node, true);
    let colors: Vec<_> = g
        .stops
        .iter()
        .map(|(_, c)| unsafe { color(*c).CGColor() })
        .collect();
    let objects: Vec<&objc2::runtime::AnyObject> = colors
        .iter()
        // SAFETY: CGColor is a toll-free bridged Core Foundation object, so a
        // reference to it is a valid reference to an Objective-C object; `colors` outlives the borrow.
        .map(|c| unsafe { &*((&**c as *const _) as *const objc2::runtime::AnyObject) })
        .collect();
    let locations: Vec<_> = g
        .stops
        .iter()
        .map(|(offset, _)| NSNumber::new_f32(*offset))
        .collect();
    unsafe {
        layer.setColors(Some(&NSArray::from_slice(&objects)));
    }
    layer.setLocations(Some(&NSArray::from_retained_slice(&locations)));
    layer.setStartPoint(CGPoint::new(g.start[0] as _, g.start[1] as _));
    let end = if g.kind == 2 {
        let radius = bounds.size.width.min(bounds.size.height) * g.end[0] as f64;
        CGPoint::new(
            g.start[0] as f64 + radius / bounds.size.width.max(1.),
            g.start[1] as f64 + radius / bounds.size.height.max(1.),
        )
    } else if g.kind == 3 {
        CGPoint::new(g.start[0] as f64, g.start[1] as f64 - 1.)
    } else {
        CGPoint::new(g.end[0] as _, g.end[1] as _)
    };
    layer.setEndPoint(end);
    unsafe {
        layer.setType(match g.kind {
            2 => kCAGradientLayerRadial,
            3 => kCAGradientLayerConic,
            _ => kCAGradientLayerAxial,
        });
    }
}

pub(super) fn apply_visual(layer: &objc2_quartz_core::CALayer, node: &Node) {
    let v = node.visual;
    layer.setOpacity(v.opacity);
    layer.setBorderWidth(v.border_width as _);
    // UIKit objects are accessed only on the main thread; CALayer retains the colors.
    unsafe {
        layer.setBorderColor(Some(&color(v.border_color).CGColor()));
    }
    unsafe {
        layer.setShadowColor(Some(&color(v.shadow_color).CGColor()));
    }
    // A layer with shadowOpacity > 0 gets an offscreen shadow pass every frame (no
    // shadowPath), even when the colour is transparent; most nodes have no shadow.
    layer.setShadowOpacity(if v.shadow_color[3] == 0 { 0. } else { 1. });
    layer.setShadowRadius(v.shadow_blur as _);
    layer.setShadowOffset(CGSize::new(v.shadow_x as _, v.shadow_y as _));
    layer.setMasksToBounds(v.clip && node.kind != Kind::NavigationPage);
    let transform = objc2_quartz_core::CATransform3D::new_translation(
        v.translate_x as _,
        v.translate_y as _,
        0.,
    )
    .rotate((v.rotation as f64).to_radians(), 0., 0., 1.)
    // RTL-mirrored icons flip about the box center like a negative X scale.
    .scale(
        if node.mirrored() {
            -v.scale_x
        } else {
            v.scale_x
        } as _,
        v.scale_y as _,
        1.,
    );
    let p = node.projection;
    let projection = objc2_quartz_core::CATransform3D {
        m11: p[0] as _,
        m12: p[1] as _,
        m13: p[2] as _,
        m14: p[3] as _,
        m21: p[4] as _,
        m22: p[5] as _,
        m23: p[6] as _,
        m24: p[7] as _,
        m31: p[8] as _,
        m32: p[9] as _,
        m33: p[10] as _,
        m34: p[11] as _,
        m41: p[12] as _,
        m42: p[13] as _,
        m43: p[14] as _,
        m44: p[15] as _,
    };
    layer.setTransform(transform.concat(projection));
}

pub(super) fn color(rgba: [u8; 4]) -> Retained<UIColor> {
    UIColor::colorWithRed_green_blue_alpha(
        rgba[0] as CGFloat / 255.,
        rgba[1] as CGFloat / 255.,
        rgba[2] as CGFloat / 255.,
        rgba[3] as CGFloat / 255.,
    )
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
