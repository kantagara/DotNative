use crate::protocol::{self, Kind, Style as UiStyle};
use std::sync::Arc;

#[derive(Clone, Debug)]
pub struct Node {
    pub kind: Kind,
    pub text: Arc<str>,
    pub style: UiStyle,
    pub layout: protocol::LayoutStyle,
    pub advanced_layout: protocol::AdvancedLayout,
    pub resolved_flow: u8,
    pub extended_layout: protocol::ExtendedLayout,
    pub visual: protocol::VisualStyle,
    pub projection: [f32; 16],
    pub background_image: Arc<[u8]>,
    pub background_fit: u8,
    pub image_tint: Option<[u8; 4]>,
    pub image_fit: u8,
    pub font_revision: u64,
    /// Content revision: replaced by a new, engine-wide unique value whenever any
    /// field of this node changes, so renderers can cache per-node work by it.
    pub revision: u64,
    pub font_asset: Option<crate::font_assets::FontAsset>,
    pub font_axes: Arc<[([u8; 4], f32)]>,
    pub text_runs: Arc<[protocol::TextRun]>,
    pub enabled: bool,
    pub decoration: protocol::BoxDecoration,
    pub z_index: i32,
    pub paint_children: Vec<u32>,
    pub gradient: Option<protocol::Gradient>,
    pub typography: protocol::TypographyStyle,
    pub behavior: protocol::LayoutBehavior,
    pub control: protocol::ControlProperties,
    pub text_input: protocol::TextInputOptions,
    pub image: Arc<[u8]>,
    pub header: protocol::HeaderOptions,
    pub bottom_navigation: protocol::BottomNavigation,
    pub desktop_navigation: protocol::DesktopNavigation,
    pub contain_scroll: bool,
    pub scroll_axis: u8,
    pub scroll_position: (u32, f32, bool),
    /// How a virtual list holds its position when rows change.
    pub scroll_anchor: Option<protocol::ScrollAnchor>,
    pub layout_observer: u32,
    pub virtual_list: bool,
    pub navigation_transition: u8,
    pub navigation_duration: f32,
    pub navigation_easing: u8,
    pub platform_view: Arc<str>,
    /// Opcode 55 (ModalHost only).
    pub modal: protocol::ModalOptions,
    /// Opcode 56 (Navigation only): native back gestures/keys must not pop the
    /// top page; they report event 35 instead.
    pub back_intercept: bool,
    pub gestures: crate::gestures::Gestures,
    pub refresh: crate::gestures::Refresh,
    pub swipe_actions: Arc<crate::gestures::SwipeActions>,
    pub children: Vec<u32>,
    /// Picker, DatePicker and WebView state (see `native_controls`).
    pub widget: crate::native_controls::Widget,
    /// Image/Icon content flips horizontally when the resolved flow is RTL.
    pub mirror_in_rtl: bool,
    pub semantics: protocol::Semantics,
    pub accessibility_actions: protocol::AccessibilityActions,
}
impl Node {
    pub fn run_style(&self, run: &protocol::TextRun) -> Self {
        let mut node = self.clone();
        node.text_runs = Arc::from([]);
        node.text = Arc::from(run.text.as_str());
        if run.mask & 1 != 0 {
            node.style.font_size = run.font_size;
        }
        if run.mask & 2 != 0 {
            node.style.foreground = run.foreground;
        }
        if run.mask & 4 != 0 {
            node.typography.weight = run.weight;
        }
        if run.mask & 8 != 0 {
            node.typography.italic = run.italic;
        }
        if run.mask & 16 != 0 {
            if run.family != node.typography.family.as_ref() {
                node.font_asset = None;
            }
            node.typography.family = run.family.clone().into();
        }
        if run.mask & 32 != 0 {
            node.typography.decoration = run.decoration;
        }
        node
    }

    pub fn background_asset(&self) -> Self {
        let mut node = self.clone();
        node.kind = Kind::Image;
        node.image = self.background_image.clone();
        node.image_fit = self.background_fit;
        node.image_tint = None;
        node.text = Arc::from("");
        node
    }

    pub fn text_alignment(&self) -> u8 {
        match self.typography.alignment {
            4 => {
                if self.resolved_flow == 2 {
                    2
                } else {
                    0
                }
            }
            5 => {
                if self.resolved_flow == 2 {
                    0
                } else {
                    2
                }
            }
            value => value,
        }
    }
    /// True when the node's resolved layout direction is right-to-left.
    pub fn is_rtl(&self) -> bool {
        self.resolved_flow == 2
    }
    /// True when adapters must flip the node's content horizontally.
    pub fn mirrored(&self) -> bool {
        self.mirror_in_rtl && self.is_rtl()
    }
    pub fn padding(&self) -> [f32; 4] {
        let mut p = self
            .extended_layout
            .padding
            .map(|v| v.unwrap_or(self.style.padding));
        let (start, end) = if self.resolved_flow == 2 {
            (2, 0)
        } else {
            (0, 2)
        };
        if let Some(value) = self.advanced_layout.logical[2] {
            p[start] = value;
        }
        if let Some(value) = self.advanced_layout.logical[3] {
            p[end] = value;
        }
        p
    }
}
