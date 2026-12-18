//! The `Surface` widget: a GtkFixed that paints a node's background, gradient,
//! images, shadow and borders around its native control.
use super::text::rgba;
use crate::Style;
use gtk::{glib, prelude::*, subclass::prelude::*};
use std::cell::{Cell, RefCell};

mod imp {
    use super::*;

    #[derive(Default)]
    pub struct Surface {
        pub style: Cell<Style>,
        pub navigation_offset: Cell<f32>,
        pub decoration: Cell<crate::protocol::BoxDecoration>,
        pub visual: Cell<crate::protocol::VisualStyle>,
        pub gradient: RefCell<Option<crate::protocol::Gradient>>,
        pub image: RefCell<Option<gtk::gdk::Texture>>,
        pub background_image: RefCell<Option<gtk::gdk::Texture>>,
        pub background_fit: Cell<u8>,
        pub image_fit: Cell<u8>,
        pub image_tint: Cell<Option<[u8; 4]>>,
    }

    #[glib::object_subclass]
    impl ObjectSubclass for Surface {
        const NAME: &'static str = "DotNativeSurface";
        type Type = super::Surface;
        type ParentType = gtk::Fixed;
    }
    impl ObjectImpl for Surface {}
    impl FixedImpl for Surface {}
    impl WidgetImpl for Surface {
        fn snapshot(&self, snapshot: &gtk::Snapshot) {
            let view = self.obj();
            snapshot.save();
            snapshot.translate(&gtk::graphene::Point::new(self.navigation_offset.get(), 0.));
            let style = self.style.get();
            let bounds =
                gtk::graphene::Rect::new(0., 0., view.width() as f32, view.height() as f32);
            let visual = self.visual.get();
            let geometry = crate::box_geometry::BoxGeometry::styles(
                self.decoration.get(),
                style.radius,
                visual.border_width,
                visual.border_color,
                bounds.width(),
                bounds.height(),
            );
            let r = geometry.radii.map(|r| gtk::graphene::Size::new(r, r));
            let outline = gtk::gsk::RoundedRect::new(bounds, r[0], r[1], r[2], r[3]);
            if visual.clip {
                snapshot.push_rounded_clip(&outline);
            }
            snapshot.append_outset_shadow(
                &outline,
                &rgba(visual.shadow_color),
                visual.shadow_x,
                visual.shadow_y,
                0.,
                visual.shadow_blur,
            );
            snapshot.push_rounded_clip(&outline);
            let c = style.background;
            snapshot.append_color(
                &gtk::gdk::RGBA::new(
                    c[0] as f32 / 255.,
                    c[1] as f32 / 255.,
                    c[2] as f32 / 255.,
                    c[3] as f32 / 255.,
                ),
                &bounds,
            );
            if let Some(g) = self.gradient.borrow().as_ref() {
                let point = |p: [f32; 2]| {
                    gtk::graphene::Point::new(p[0] * bounds.width(), p[1] * bounds.height())
                };
                let stops: Vec<_> = g
                    .stops
                    .iter()
                    .map(|(offset, color)| gtk::gsk::ColorStop::new(*offset, rgba(*color)))
                    .collect();
                match g.kind {
                    2 => {
                        let radius = g.end[0] * bounds.width().min(bounds.height());
                        if radius > 0. {
                            snapshot.append_radial_gradient(
                                &bounds,
                                &point(g.start),
                                radius,
                                radius,
                                0.,
                                1.,
                                &stops,
                            );
                        }
                    }
                    3 => snapshot.append_conic_gradient(&bounds, &point(g.start), 0., &stops),
                    _ => snapshot.append_linear_gradient(
                        &bounds,
                        &point(g.start),
                        &point(g.end),
                        &stops,
                    ),
                }
            }
            if let Some(image) = self.background_image.borrow().as_ref() {
                let r = crate::image_fit::rect(
                    self.background_fit.get(),
                    [image.width() as f32, image.height() as f32],
                    [bounds.width(), bounds.height()],
                );
                if r[2] > 0. && r[3] > 0. {
                    snapshot
                        .append_texture(image, &gtk::graphene::Rect::new(r[0], r[1], r[2], r[3]));
                }
            }
            snapshot.pop();
            if let Some(image) = self.image.borrow().as_ref() {
                let r = crate::image_fit::rect(
                    self.image_fit.get(),
                    [image.width() as f32, image.height() as f32],
                    [bounds.width(), bounds.height()],
                );
                if let Some(c) = self.image_tint.get() {
                    let mut matrix = [0.; 16];
                    matrix[15] = c[3] as f32 / 255.;
                    snapshot.push_color_matrix(
                        &gtk::graphene::Matrix::from_float(matrix),
                        &gtk::graphene::Vec4::new(
                            c[0] as f32 / 255.,
                            c[1] as f32 / 255.,
                            c[2] as f32 / 255.,
                            0.,
                        ),
                    );
                }
                if r[2] > 0. && r[3] > 0. {
                    snapshot
                        .append_texture(image, &gtk::graphene::Rect::new(r[0], r[1], r[2], r[3]));
                }
                if self.image_tint.get().is_some() {
                    snapshot.pop();
                }
            }
            self.parent_snapshot(snapshot);
            draw_borders(snapshot, &bounds, &geometry);
            #[cfg(feature = "dev-host")]
            if view.has_css_class(super::super::picker::CLASS) {
                snapshot.append_border(
                    &outline,
                    &[2.; 4],
                    &[gtk::gdk::RGBA::new(0.15, 0.56, 1., 1.); 4],
                );
            }
            if visual.clip {
                snapshot.pop();
            }
            snapshot.restore();
        }
    }
}
glib::wrapper! {
    pub struct Surface(ObjectSubclass<imp::Surface>)
        @extends gtk::Widget, gtk::Fixed,
        @implements gtk::Accessible, gtk::Buildable, gtk::ConstraintTarget;
}

fn cairo_path(ctx: &gtk::cairo::Context, path: &crate::box_geometry::Path) {
    use crate::box_geometry::Segment::*;
    ctx.new_path();
    for command in path {
        match *command {
            Move(x, y) => ctx.move_to(x as f64, y as f64),
            Line(x, y) => ctx.line_to(x as f64, y as f64),
            Curve([a, b, c, d, e, f]) => {
                ctx.curve_to(a as f64, b as f64, c as f64, d as f64, e as f64, f as f64)
            }
            Close => ctx.close_path(),
        }
    }
}
pub(super) fn draw_borders(
    snapshot: &gtk::Snapshot,
    bounds: &gtk::graphene::Rect,
    geometry: &crate::box_geometry::BoxGeometry,
) {
    if geometry
        .borders
        .iter()
        .all(|b| b.width == 0. || b.color[3] == 0)
    {
        return;
    }
    let ctx = snapshot.append_cairo(bounds);
    for (i, border) in geometry.borders.iter().enumerate() {
        if border.width <= 0. || border.color[3] == 0 {
            continue;
        }
        ctx.save().expect("cairo save");
        cairo_path(&ctx, &geometry.ring);
        ctx.set_fill_rule(gtk::cairo::FillRule::EvenOdd);
        ctx.clip();
        ctx.set_antialias(gtk::cairo::Antialias::None);
        cairo_path(&ctx, &geometry.wedges[i]);
        ctx.clip();
        ctx.set_antialias(gtk::cairo::Antialias::Default);
        let [r, g, b, a] = border.color.map(|v| v as f64 / 255.);
        ctx.set_source_rgba(r, g, b, a);
        if border.style == 0 {
            ctx.paint().expect("border fill");
        } else {
            cairo_path(&ctx, &geometry.center);
            let w = border.width as f64;
            ctx.set_line_width(w);
            let dash = if border.style == 1 {
                [w * 3., w * 2.]
            } else {
                [w * 0.001, w * 2.]
            };
            ctx.set_dash(&dash, 0.);
            ctx.set_line_cap(if border.style == 2 {
                gtk::cairo::LineCap::Round
            } else {
                gtk::cairo::LineCap::Butt
            });
            ctx.stroke().expect("border stroke");
        }
        ctx.restore().expect("cairo restore");
    }
}
