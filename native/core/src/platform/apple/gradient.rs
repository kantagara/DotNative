//! The `CAGradientLayer` decoration shared by UIKit and AppKit views.
use super::kit::color;
use crate::Node;
use objc2_core_foundation::CGPoint;
use objc2_foundation::NSString;

// UIKit marks `CGColor` unsafe; AppKit does not.
#[allow(unused_unsafe)]
pub(crate) fn apply_gradient(parent: &objc2_quartz_core::CALayer, node: &Node) {
    use objc2_foundation::{NSArray, NSNumber};
    use objc2_quartz_core::{
        kCAGradientLayerAxial, kCAGradientLayerConic, kCAGradientLayerRadial, CAGradientLayer,
    };
    // CALayer hierarchy is confined to the UI thread; these are framework-owned decoration layers.
    // SAFETY: `parent` is a live CALayer borrowed from the caller; `sublayers` returns a retained
    //         snapshot. Main thread only.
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
    super::box_layers::clip(&layer, node, true);
    let colors: Vec<_> = g
        .stops
        .iter()
        // SAFETY: `color(*c)` is a live platform color for the duration of the call; `CGColor` returns a
        //         retained CGColor that `colors` keeps alive.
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
    // SAFETY: `objects` borrows the CGColors held in `colors` (alive until the end of the function),
    //         which is what CAGradientLayer.colors expects; the layer retains its own copy.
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
    // SAFETY: `layer` is a live CAGradientLayer and the type values are framework constants.
    unsafe {
        layer.setType(match g.kind {
            2 => kCAGradientLayerRadial,
            3 => kCAGradientLayerConic,
            _ => kCAGradientLayerAxial,
        });
    }
}
