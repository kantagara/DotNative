use super::Node;
use crate::{Error, Result};
use taffy::prelude::{AvailableSpace, Size};

/// The Step 4 platform measures native leaf CONTENT only, excluding protocol
/// padding (Taffy adds that exactly once). Respect known dimensions and available
/// content width when measuring multiline text. No video/pixel buffers enter here.
pub trait Measure {
    /// Opt into a smaller measurement history for small live trees.
    /// This affects retention only. A miss still measures native content.
    fn adaptive_measure_cache(&self) -> bool {
        false
    }
    /// Opt in only when Text and Button cells measure intrinsic size at the
    /// effective width, independently of height. The engine applies known
    /// dimensions after retrieving the intrinsic size.
    fn width_only_text_measurement(&self) -> bool {
        false
    }
    /// Validate platform-specific style support before committing any state.
    fn validate_style(&self, _node: &Node) -> Result<()> {
        Ok(())
    }
    /// Space occupied by non-overlay native scrollbars, in logical units.
    fn scrollbar_width(&self) -> f32 {
        0.
    }
    /// Bottom system gesture inset; native bottom navigation owns it when present.
    fn bottom_safe_area(&self) -> f32 {
        0.
    }
    fn navigation_bar_height(&mut self, _width: f32) -> f32 {
        0.
    }
    fn measure(
        &mut self,
        node: &Node,
        known: Size<Option<f32>>,
        available: Size<AvailableSpace>,
    ) -> Result<Size<f32>>;
    /// `measure` for a text-bearing leaf (Text, Button) whose measured content
    /// the engine has named: every call with the same non-zero `content` is
    /// about a node that measures identically, whatever its ID, so an adapter
    /// can keep a prototype configured per value instead of configuring one
    /// for every question. Values are never reused for another content. Zero
    /// names nothing.
    fn measure_content(
        &mut self,
        node: &Node,
        _content: u64,
        known: Size<Option<f32>>,
        available: Size<AvailableSpace>,
    ) -> Result<Size<f32>> {
        self.measure(node, known, available)
    }
}
/// Production-safe default: refuse leaf layout until a native measurer exists.
/// There is deliberately no character-count approximation masquerading as typography.
pub struct RequireNativeMeasure;
impl Measure for RequireNativeMeasure {
    fn measure(
        &mut self,
        _: &Node,
        _: Size<Option<f32>>,
        _: Size<AvailableSpace>,
    ) -> Result<Size<f32>> {
        Err(Error::Measurement(
            "native leaf measurer is not installed (Step 4)",
        ))
    }
}
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Frame {
    pub x: f32,
    pub y: f32,
    pub width: f32,
    pub height: f32,
}
