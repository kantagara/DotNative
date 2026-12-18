//! The layer styling (opacity, border, shadow, clipping, transform and projection)
//! both toolkits apply to a view's backing `CALayer`.
use super::kit::color;
use crate::{Kind, Node};
use objc2_core_foundation::CGSize;
use objc2_quartz_core::{CALayer, CATransform3D};

/// Applies everything except the transform and returns it, because AppKit has to
/// re-center it around its top-left anchor before it can be set.
// UIKit marks `CGColor` unsafe; AppKit does not.
#[allow(unused_unsafe)]
pub(crate) fn apply_visual(layer: &CALayer, node: &Node) -> CATransform3D {
    let v = node.visual;
    layer.setOpacity(v.opacity);
    layer.setBorderWidth(v.border_width as _);
    // Native objects are accessed only on the main thread; CALayer retains the colors.
    // SAFETY: `layer` is a live CALayer borrowed from the caller; `color(..).CGColor()` is retained by
    //         the layer, and the temporary lives to the end of the statement. Main thread only.
    unsafe {
        layer.setBorderColor(Some(&color(v.border_color).CGColor()));
    }
    // SAFETY: `layer` is a live CALayer borrowed from the caller; `color(..).CGColor()` is retained by
    //         the layer, and the temporary lives to the end of the statement. Main thread only.
    unsafe {
        layer.setShadowColor(Some(&color(v.shadow_color).CGColor()));
    }
    // A layer with shadowOpacity > 0 gets an offscreen shadow pass every frame (no
    // shadowPath), even when the colour is transparent; most nodes have no shadow.
    layer.setShadowOpacity(if v.shadow_color[3] == 0 { 0. } else { 1. });
    layer.setShadowRadius(v.shadow_blur as _);
    layer.setShadowOffset(CGSize::new(v.shadow_x as _, v.shadow_y as _));
    layer.setMasksToBounds(v.clip && node.kind != Kind::NavigationPage);
    let transform = CATransform3D::new_translation(v.translate_x as _, v.translate_y as _, 0.)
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
    let projection = CATransform3D {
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
    transform.concat(projection)
}
