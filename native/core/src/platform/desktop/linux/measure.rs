//! Measures nodes by laying out detached GTK prototype widgets.
use super::configure::{configure_control, line_limited, line_limited_height};
use super::widgets::native_control;
use crate::{AvailableSpace, Error, Kind, Measure, Node, Result, Size};
use gtk::prelude::*;
use std::{cell::Cell, collections::HashMap, rc::Rc};

#[derive(Default)]
pub(super) struct NativeMeasurer {
    prototypes: HashMap<u8, gtk::Widget>,
}
impl Measure for NativeMeasurer {
    // Optional presentation degrades; only invalid input rejects a batch.
    fn validate_style(&self, node: &Node) -> Result<()> {
        if node.kind == Kind::TextField && node.text_input.multiline() {
            crate::platform::desktop::warn_once(
                "GTK: multiline TextField renders as a single-line entry",
            );
        }
        if node.kind != Kind::Text
            && node.typography.max_lines > 0
            && matches!(node.typography.overflow, 1 | 2)
        {
            crate::platform::desktop::warn_once(
                "GTK: line limits with wrap/clip overflow apply to Text only",
            );
        }
        crate::platform::desktop::font_assets_linux::register(node)
    }
    fn measure(
        &mut self,
        node: &Node,
        known: Size<Option<f32>>,
        available: Size<AvailableSpace>,
    ) -> Result<Size<f32>> {
        if node.kind == Kind::PlatformView {
            return Ok(Size {
                width: known.width.unwrap_or(0.),
                height: known.height.unwrap_or(0.),
            });
        }
        // GTK has no Picker/DatePicker/WebView backend yet: empty layout slots.
        if let Some(size) = crate::native_controls::placeholder_size(node, known) {
            return Ok(size);
        }
        // Detached prototypes are bounded by control kind; images/headers retain no cache.
        let reusable = matches!(
            node.kind,
            Kind::Text
                | Kind::Button
                | Kind::TextField
                | Kind::Switch
                | Kind::Slider
                | Kind::RadioButton
        );
        let widget = if reusable {
            if let Some(widget) = self.prototypes.get(&(node.kind as u8)) {
                configure_control(widget, node);
                widget.clone()
            } else {
                let widget = native_control(node, 0, Rc::new(Cell::new(true)))?
                    .ok_or(Error::Measurement("unsupported GTK leaf"))?;
                self.prototypes.insert(node.kind as u8, widget.clone());
                widget
            }
        } else {
            native_control(node, 0, Rc::new(Cell::new(true)))?
                .ok_or(Error::Measurement("unsupported GTK leaf"))?
        };
        let (minimum, natural, _, _) = widget.measure(gtk::Orientation::Horizontal, -1);
        let width = known
            .width
            .unwrap_or(match available.width {
                AvailableSpace::Definite(width) => (natural as f32).min(width).max(0.),
                AvailableSpace::MinContent => minimum as f32,
                AvailableSpace::MaxContent => natural as f32,
            })
            .max(0.);
        // GTK requires for_size >= minimum, even when the layout engine probes
        // a zero-width slot. Preserve the requested width in the returned size.
        let for_size = (width.ceil() as i32).max(minimum);
        let (_, mut height, _, _) = widget.measure(gtk::Orientation::Vertical, for_size);
        if line_limited(node) {
            if let Some(limited) = line_limited_height(&widget, node, for_size) {
                height = height.min(limited);
            }
        }
        Ok(Size {
            width,
            height: known.height.unwrap_or(height as f32).max(0.),
        })
    }
}
