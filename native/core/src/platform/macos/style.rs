use super::*;
use crate::platform::apple::visual;

pub(super) fn apply_visual(
    layer: &objc2_quartz_core::CALayer,
    node: &Node,
) -> objc2_quartz_core::CATransform3D {
    let transform = visual::apply_visual(layer, node);
    // AppKit uses a top-left anchor for backing layers. The public transform
    // contract uses the box center; conjugate without changing AppKit's anchor.
    let bounds = layer.bounds();
    let anchor = layer.anchorPoint();
    let pivot_x = bounds.size.width * (0.5 - anchor.x);
    let pivot_y = bounds.size.height * (0.5 - anchor.y);
    centered_transform(transform, pivot_x, pivot_y)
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

// Retain only the uniform attributes, never the label string. A handful of
// styles covers alternating labels during both measurement and presentation.
fn label_value(n: &Node) -> Retained<objc2_foundation::NSAttributedString> {
    use objc2::AnyThread;
    use objc2_foundation::{NSAttributedString, NSDictionary};
    type Key = (crate::protocol::TypographyStyle, f32, [u8; 4], u8);
    type Attributes = Retained<NSDictionary<NSString, objc2::runtime::AnyObject>>;
    thread_local! {
        static STYLES: std::cell::RefCell<Vec<(Key, Attributes)>> = const { std::cell::RefCell::new(Vec::new()) };
    }
    if n.text.is_empty()
        || !n.text_runs.is_empty()
        || n.font_asset.is_some()
        || !n.font_axes.is_empty()
        || !n.typography.family.is_empty()
    {
        return attributed_text(n).into_super();
    }
    let key = (
        n.typography.clone(),
        n.style.font_size,
        n.style.foreground,
        n.text_alignment(),
    );
    let attrs = STYLES.with_borrow(|styles| {
        styles
            .iter()
            .find(|(k, _)| *k == key)
            .map(|(_, v)| v.clone())
    });
    if let Some(attrs) = attrs {
        // SAFETY: these attributes were produced by attributed_text for this same style.
        return unsafe {
            NSAttributedString::initWithString_attributes(
                NSAttributedString::alloc(),
                &NSString::from_str(&n.text),
                Some(&attrs),
            )
        };
    }
    let value = attributed_text(n);
    // SAFETY: a nonempty uniform label has one run starting at UTF-16 index zero.
    let attrs = unsafe { value.attributesAtIndex_effectiveRange(0, std::ptr::null_mut()) };
    STYLES.with_borrow_mut(|styles| {
        if styles.len() == 4 {
            styles.remove(0);
        }
        styles.push((key, attrs));
    });
    value.into_super()
}

#[cfg(test)]
#[test]
fn uniform_label_attributes_match_fresh_values_across_reuse_and_eviction() {
    let mut engine = crate::tests::engine();
    engine.flush(&crate::tests::initial()).unwrap();
    let mut n = engine.node(2).unwrap().clone();
    n.typography.alignment = 4;
    for i in 0..9 {
        match i {
            1 => n.resolved_flow = 2,
            2 => n.style.font_size += 3.,
            3 => n.style.foreground = [255, 80, 0, 200],
            4 => n.typography.weight = 700,
            5 => n.typography.letter_spacing = 2.,
            6 => n.typography.decoration = 3,
            7 => n.typography.family = "Helvetica".into(),
            8 => n.typography.family = "".into(),
            _ => {}
        }
        for text in ["Hello", "Ćao 🦀", ""] {
            n.text = text.into();
            assert!(label_value(&n).isEqualToAttributedString(&attributed_text(&n)));
        }
    }
}

pub(super) fn configure_label(view: &NSTextField, n: &Node) {
    if view.alignment() != text_alignment(n) {
        view.setAlignment(text_alignment(n));
    }
    if view.maximumNumberOfLines() != max_lines(n) {
        view.setMaximumNumberOfLines(max_lines(n));
    }
    if view.lineBreakMode() != line_break(n) {
        view.setLineBreakMode(line_break(n));
    }
    // Uniform nonempty values already specify font and color for every glyph.
    if n.text.is_empty() || !n.text_runs.is_empty() {
        view.setFont(Some(&styled_font(n)));
        view.setTextColor(Some(&color(n.style.foreground)));
    }
    view.setAttributedStringValue(&label_value(n));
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
