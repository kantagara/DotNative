//! Pixel-level smoke scenario: image fit/tint and border painting rendered
//! through GSK's cairo renderer.
use super::{flush, surface::draw_borders, REGISTRY};
use gtk::{prelude::*, subclass::prelude::*};

pub(super) fn rendered_pixels(window: &gtk::Window) {
    let renderer = gtk::gsk::CairoRenderer::new();
    renderer
        .realize(window.surface().as_ref())
        .expect("smoke renderer");
    let mut retained = None;
    for (index, (fit, tint)) in [
        (0u8, false),
        (1, false),
        (2, false),
        (3, false),
        (4, false),
        (0, true),
        (0, false),
    ]
    .into_iter()
    .enumerate()
    {
        flush(&crate::platform::desktop::smoke_image(
            index == 0,
            fit,
            tint,
        ))
        .expect("image style apply/reset");
        REGISTRY.with(|r| {
            let r = r.borrow();
            let entry = &r.as_ref().unwrap().entries[&4];
            assert_eq!(
                r.as_ref().unwrap().entries[&1]
                    .surface
                    .imp()
                    .background_image
                    .borrow()
                    .is_some(),
                tint
            );
            if let Some(old) = &retained {
                assert_eq!(old, &entry.surface);
            } else {
                retained = Some(entry.surface.clone());
            }
            assert!(entry.surface.imp().image.borrow().is_some());
            entry.surface.allocate(64, 64, -1, None);
            let snapshot = gtk::Snapshot::new();
            entry.surface.imp().snapshot(&snapshot);
            let node = snapshot.to_node().expect("image snapshot");
            let texture =
                renderer.render_texture(&node, Some(&gtk::graphene::Rect::new(0., 0., 64., 64.)));
            let mut pixels = vec![0u8; 64 * 64 * 4];
            texture.download(&mut pixels, 64 * 4);
            let pixel = |x: usize, y: usize| {
                u32::from_ne_bytes(
                    pixels[(y * 64 + x) * 4..(y * 64 + x) * 4 + 4]
                        .try_into()
                        .unwrap(),
                )
            };
            let alpha = pixel(8, 8) >> 24;
            assert_eq!(alpha > 200, fit == 1 || fit == 2, "fit clipping {fit}");
            if fit == 0 {
                let left = pixel(16, 32);
                let right = pixel(48, 32);
                if tint {
                    assert!(
                        (left >> 24).abs_diff(128) < 3 && ((left >> 8) & 255).abs_diff(128) < 3,
                        "opaque source tint: {left:x}"
                    );
                    assert!(
                        (right >> 24).abs_diff(64) < 3 && ((right >> 8) & 255).abs_diff(64) < 3,
                        "alpha mask tint: {right:x}"
                    );
                } else {
                    assert_eq!(left, 0xffff0000);
                    assert!(
                        (right >> 24).abs_diff(128) < 3 && (right & 255).abs_diff(128) < 3,
                        "original colors: {right:x}"
                    );
                }
            }
        });
    }
    // Render the actual native border painter, including transparent dash gaps.
    for style in 0..=2 {
        let decoration = crate::protocol::BoxDecoration {
            corners: Some([20., 0., 0., 0.]),
            borders: [Some(crate::protocol::BorderSide {
                width: 4.,
                color: [255, 0, 0, 255],
                style,
            }); 4],
        };
        let geometry =
            crate::box_geometry::BoxGeometry::styles(decoration, 0., 0., [0; 4], 64., 64.);
        let snapshot = gtk::Snapshot::new();
        let bounds = gtk::graphene::Rect::new(0., 0., 64., 64.);
        draw_borders(&snapshot, &bounds, &geometry);
        let texture = renderer.render_texture(snapshot.to_node().unwrap(), Some(&bounds));
        let mut pixels = vec![0u8; 64 * 64 * 4];
        texture.download(&mut pixels, 64 * 4);
        let alpha = |x: usize, y: usize| pixels[(y * 64 + x) * 4 + 3];
        assert_eq!(alpha(0, 0), 0, "rounded corner");
        assert_eq!(alpha(32, 32), 0, "hollow border");
        let painted = (24..60).filter(|&x| alpha(x, 2) > 200).count();
        if style == 0 {
            assert_eq!(painted, 36);
            assert!(alpha(62, 62) > 200);
        } else {
            assert!(painted > 0 && painted < 36, "dash gaps {style}: {painted}");
        }
    }
    println!("PASS GTK asymmetric rounded border, solid/dashed/dotted rendered pixels");
    renderer.unrealize();
    println!("PASS GTK image fit/tint rendered pixels, background reset, stable identity and sibling z-order");
}
