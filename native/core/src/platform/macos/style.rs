use super::*;

pub(super) fn apply_visual(
    layer: &objc2_quartz_core::CALayer,
    node: &Node,
) -> objc2_quartz_core::CATransform3D {
    let v = node.visual;
    layer.setOpacity(v.opacity);
    layer.setBorderWidth(v.border_width as _);
    layer.setBorderColor(Some(&color(v.border_color).CGColor()));
    layer.setShadowColor(Some(&color(v.shadow_color).CGColor()));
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
    // AppKit uses a top-left anchor for backing layers. The public transform
    // contract uses the box center; conjugate without changing AppKit's anchor.
    let bounds = layer.bounds();
    let anchor = layer.anchorPoint();
    let pivot_x = bounds.size.width * (0.5 - anchor.x);
    let pivot_y = bounds.size.height * (0.5 - anchor.y);
    centered_transform(transform.concat(projection), pivot_x, pivot_y)
}
pub(super) fn centered_transform(
    transform: objc2_quartz_core::CATransform3D,
    x: f64,
    y: f64,
) -> objc2_quartz_core::CATransform3D {
    use objc2_quartz_core::CATransform3D;
    CATransform3D::new_translation(-x, -y, 0.)
        .concat(transform)
        .concat(CATransform3D::new_translation(x, y, 0.))
}
pub(super) fn label(mtm: MainThreadMarker) -> Retained<NSTextField> {
    let label = NSTextField::labelWithString(&NSString::from_str(""), mtm);
    label.setMaximumNumberOfLines(0);
    label.setLineBreakMode(NSLineBreakMode::ByWordWrapping);
    label
}
pub(super) fn configure_label(view: &NSTextField, n: &Node) {
    view.setStringValue(&NSString::from_str(&n.text));
    view.setAlignment(text_alignment(n));
    view.setMaximumNumberOfLines(max_lines(n));
    view.setLineBreakMode(line_break(n));
    view.setFont(Some(&styled_font(n)));
    view.setTextColor(Some(&color(n.style.foreground)));
    view.setAttributedStringValue(&attributed_text(n));
}
pub(super) fn configure_button(view: &NSButton, n: &Node) {
    view.setAttributedTitle(&attributed_text(n));
    view.setAlignment(text_alignment(n));
    view.setLineBreakMode(line_break(n));
    view.setFont(Some(&styled_font(n)));
    view.setBordered(false);
    view.setContentTintColor(Some(&color(n.style.foreground)));
}
// The AppKit adapter's name for the shared Core Animation transaction guard.
pub(super) use crate::platform::apple::transaction::NoLayerAnimations as NoAnimations;

#[cfg(test)]
mod transform_tests {
    use super::centered_transform;
    use objc2_quartz_core::CATransform3D;

    fn project(m: CATransform3D, x: f64, y: f64) -> (f64, f64) {
        let w = x * m.m14 + y * m.m24 + m.m44;
        (
            (x * m.m11 + y * m.m21 + m.m41) / w,
            (x * m.m12 + y * m.m22 + m.m42) / w,
        )
    }

    #[test]
    fn backing_layer_projection_uses_the_box_center() {
        let mut projection = CATransform3D::new_scale(1., 0.85, 1.);
        projection.m24 = -0.0013;
        projection.m44 = 1.027;
        projection.m43 = -9.;
        let centered = centered_transform(projection, 43., 18.);
        for (x, y) in [(0., 0.), (43., 18.), (86., 36.), (23., 9.)] {
            let relative = project(projection, x - 43., y - 18.);
            let actual = project(centered, x, y);
            assert!((actual.0 - (relative.0 + 43.)).abs() < 1e-9);
            assert!((actual.1 - (relative.1 + 18.)).abs() < 1e-9);
        }
    }

    #[test]
    fn centering_preserves_translation_and_center_anchored_layers() {
        let translation = CATransform3D::new_translation(5., -8., 0.);
        assert_eq!(
            project(centered_transform(translation, 43., 18.), 43., 18.),
            (48., 10.)
        );
        assert_eq!(centered_transform(translation, 0., 0.), translation);
    }
}
