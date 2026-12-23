//! Plain data records produced by the wire decoder.

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Kind {
    VStack,
    Text,
    Button,
    ScrollView,
    TextField,
    Switch,
    Slider,
    Image,
    Icon,
    Navigation,
    NavigationPage,
    RadioButton,
    NavigationHeader,
    BottomNavigationBar,
    DesktopNavigation,
    PlatformView,
    ModalHost,
    Picker,
    DatePicker,
    WebView,
}
impl Kind {
    pub fn is_container(self) -> bool {
        matches!(
            self,
            Self::VStack
                | Self::ScrollView
                | Self::Navigation
                | Self::NavigationPage
                | Self::DesktopNavigation
                | Self::ModalHost
        )
    }
    pub fn wire_id(self) -> i32 {
        match self {
            Self::VStack => 1,
            Self::Text => 2,
            Self::Button => 3,
            Self::ScrollView => 4,
            Self::TextField => 5,
            Self::Switch => 6,
            Self::Slider => 7,
            Self::Image => 8,
            Self::Icon => 9,
            Self::Navigation => 10,
            Self::NavigationPage => 11,
            Self::RadioButton => 12,
            Self::NavigationHeader => 13,
            Self::BottomNavigationBar => 14,
            Self::DesktopNavigation => 15,
            Self::PlatformView => 16,
            Self::ModalHost => 17,
            Self::Picker => 18,
            Self::DatePicker => 19,
            Self::WebView => 20,
        }
    }
}
#[derive(Clone, Debug, PartialEq, Default)]
pub struct DesktopNavigation {
    pub theme: u32,
    pub selected: i32,
    pub open: bool,
    pub width: f32,
    pub title: std::sync::Arc<str>,
    pub items: Vec<(std::sync::Arc<str>, std::sync::Arc<str>)>,
}
/// Opcode 42 record of a virtual list: how it holds its position when rows change.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct ScrollAnchor {
    /// The requested offset of opcode 35 applies when this value changes.
    pub jump: u32,
    /// Distance the managed anchor row moved since `jump`; a fallback for `list_anchor`.
    pub shift: f32,
    /// Follow the end while within this distance of it. Negative: never.
    pub tolerance: f32,
    /// The jump goes to the end; opcode 35 holds an estimate of it.
    pub end: bool,
}
/// Opcode 55 presentation record of a `Kind::ModalHost` node.
#[derive(Clone, Debug, PartialEq, Default)]
pub struct ModalOptions {
    /// 0 full screen, 1 sheet.
    pub style: u8,
    pub flags: u8,
    /// Initially selected detent index (sheets only).
    pub selected: u8,
    /// (kind, value): 0 medium, 1 large, 2 fixed height in logical points.
    pub detents: Vec<(u8, f32)>,
}
impl ModalOptions {
    pub const GRABBER: u8 = 1;
    pub const DISMISS_ON_DRAG: u8 = 2;
    pub const CONFIRM_DISMISS: u8 = 4;
    pub const ANIMATED: u8 = 8;
    pub const PRESENTED: u8 = 16;
    pub(crate) const FLAG_MASK: u8 = 31;
    pub fn presented(&self) -> bool {
        self.flags & Self::PRESENTED != 0
    }
    pub fn has(&self, flag: u8) -> bool {
        self.flags & flag != 0
    }
}
#[derive(Clone, Debug, PartialEq, Default)]
pub struct BottomNavigation {
    pub selected: usize,
    pub items: Vec<(u32, std::sync::Arc<str>)>,
}
#[derive(Clone, Debug, PartialEq)]
pub struct HeaderOptions {
    pub visible: bool,
    pub back_visible: bool,
    pub can_pop: bool,
    pub large_title: bool,
    pub opacity: f32,
    pub leading: usize,
    pub actions: Vec<std::sync::Arc<str>>,
}
impl Default for HeaderOptions {
    fn default() -> Self {
        Self {
            visible: true,
            back_visible: true,
            can_pop: false,
            large_title: false,
            opacity: 1.,
            leading: 0,
            actions: vec![],
        }
    }
}
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct TextInputOptions {
    pub keyboard: u8,
    pub action: u8,
    pub capitalization: u8,
    pub autofill: u8,
    pub flags: u8,
    pub placeholder_color: Option<[u8; 4]>,
}
impl Default for TextInputOptions {
    fn default() -> Self {
        Self {
            keyboard: 0,
            action: 0,
            capitalization: 0,
            autofill: 0,
            flags: 4,
            placeholder_color: None,
        }
    }
}
impl TextInputOptions {
    pub fn password(self) -> bool {
        self.flags & 1 != 0
    }
    pub fn multiline(self) -> bool {
        self.flags & 2 != 0
    }
    pub fn autocorrect(self) -> bool {
        self.flags & 4 != 0 && !self.password()
    }
}

#[derive(Clone, Debug, PartialEq)]
pub struct ControlProperties {
    pub value: f32,
    pub minimum: f32,
    pub maximum: f32,
    pub focus_revision: u32,
    pub focus_requested: bool,
    pub placeholder: std::sync::Arc<str>,
}
impl Default for ControlProperties {
    fn default() -> Self {
        Self {
            value: 0.,
            minimum: 0.,
            maximum: 1.,
            focus_revision: 0,
            focus_requested: false,
            placeholder: std::sync::Arc::from(""),
        }
    }
}
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Style {
    pub padding: f32,
    pub background: [u8; 4],
    pub radius: f32,
    pub foreground: [u8; 4],
    pub font_size: f32,
}
impl Default for Style {
    fn default() -> Self {
        Self {
            padding: 0.,
            background: [0; 4],
            radius: 0.,
            foreground: [0, 0, 0, 255],
            font_size: 17.,
        }
    }
}
#[derive(Clone, Copy, Debug, PartialEq, Default)]
pub struct LayoutStyle {
    pub width: Option<f32>,
    pub height: Option<f32>,
    pub gap: f32,
    pub grow: f32,
    pub shrink: f32,
    pub direction: u8,
    pub main_alignment: u8,
    pub cross_alignment: u8,
}
#[derive(Clone, Copy, Debug, PartialEq, Default)]
pub struct ExtendedLayout {
    pub margin: [f32; 4],
    pub min_width: Option<f32>,
    pub min_height: Option<f32>,
    pub max_width: Option<f32>,
    pub max_height: Option<f32>,
    pub basis: Option<f32>,
    pub wrap: u8,
    pub align_self: u8,
    pub padding: [Option<f32>; 4],
}
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct VisualStyle {
    pub opacity: f32,
    pub border_width: f32,
    pub border_color: [u8; 4],
    pub shadow_color: [u8; 4],
    pub shadow_blur: f32,
    pub shadow_x: f32,
    pub shadow_y: f32,
    pub translate_x: f32,
    pub translate_y: f32,
    pub scale_x: f32,
    pub scale_y: f32,
    pub rotation: f32,
    pub clip: bool,
}
impl Default for VisualStyle {
    fn default() -> Self {
        Self {
            opacity: 1.,
            border_width: 0.,
            border_color: [0; 4],
            shadow_color: [0; 4],
            shadow_blur: 0.,
            shadow_x: 0.,
            shadow_y: 0.,
            translate_x: 0.,
            translate_y: 0.,
            scale_x: 1.,
            scale_y: 1.,
            rotation: 0.,
            clip: true,
        }
    }
}
#[derive(Clone, Debug, PartialEq)]
pub struct TypographyStyle {
    pub family: std::sync::Arc<str>,
    pub weight: u16,
    pub italic: bool,
    pub alignment: u8,
    pub max_lines: i32,
    pub overflow: u8,
    pub letter_spacing: f32,
    pub line_height: f32,
    pub decoration: u8,
}
impl Default for TypographyStyle {
    fn default() -> Self {
        Self {
            family: std::sync::Arc::from(""),
            weight: 400,
            italic: false,
            alignment: 0,
            max_lines: -1,
            overflow: 0,
            letter_spacing: 0.,
            line_height: 0.,
            decoration: 0,
        }
    }
}
#[derive(Clone, Copy, Debug, PartialEq, Default)]
pub struct LayoutBehavior {
    pub width_percent: Option<f32>,
    pub height_percent: Option<f32>,
    pub aspect_ratio: Option<f32>,
    pub position: u8,
    pub visibility: u8,
    pub insets: [Option<f32>; 4],
}
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct GridTrack {
    pub unit: u8,
    pub value: f32,
}
#[derive(Clone, Debug, PartialEq)]
pub struct AdvancedLayout {
    pub flow: u8,
    pub align_content: u8,
    pub reverse: bool,
    pub grid: bool,
    pub row_gap: Option<f32>,
    pub column_gap: Option<f32>,
    pub logical: [Option<f32>; 6],
    pub column: u16,
    pub column_span: u16,
    pub row: u16,
    pub row_span: u16,
    pub columns: Vec<GridTrack>,
    pub rows: Vec<GridTrack>,
}
impl Default for AdvancedLayout {
    fn default() -> Self {
        Self {
            flow: 0,
            align_content: 0,
            reverse: false,
            grid: false,
            row_gap: None,
            column_gap: None,
            logical: [None; 6],
            column: 0,
            column_span: 1,
            row: 0,
            row_span: 1,
            columns: vec![],
            rows: vec![],
        }
    }
}
#[derive(Clone, Debug, PartialEq)]
pub struct Gradient {
    pub kind: u8,
    pub start: [f32; 2],
    pub end: [f32; 2],
    pub stops: Vec<(f32, [u8; 4])>,
}
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct BorderSide {
    pub width: f32,
    pub color: [u8; 4],
    pub style: u8,
}
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct BoxDecoration {
    pub corners: Option<[f32; 4]>,
    pub borders: [Option<BorderSide>; 4],
}

#[derive(Clone, Debug, PartialEq)]
pub struct TextRun {
    pub text: String,
    pub mask: u8,
    pub font_size: f32,
    pub foreground: [u8; 4],
    pub weight: u16,
    pub italic: bool,
    pub family: String,
    pub decoration: u8,
}
/// Accessibility semantics (opcode 50). All-zero/empty is the platform default.
#[derive(Clone, Debug, PartialEq, Default)]
pub struct Semantics {
    pub role: u8,
    pub heading: u8,
    pub checked: u8,
    pub expanded: u8,
    pub flags: u8,
    pub live: u8,
    pub sort_key: f32,
    pub label: std::sync::Arc<str>,
    pub hint: std::sync::Arc<str>,
    pub value: std::sync::Arc<str>,
}
impl Semantics {
    pub const SELECTED: u8 = 1;
    pub const DISABLED: u8 = 2;
    pub const BUSY: u8 = 4;
    pub const HIDDEN: u8 = 8;
    pub const MERGE: u8 = 16;
    pub const SORT_KEY: u8 = 32;
    pub const MAX_ROLE: u8 = 15;
    pub fn has(&self, flag: u8) -> bool {
        self.flags & flag != 0
    }
}
/// Accessibility actions (opcode 51): standard bits plus named custom actions.
#[derive(Clone, Debug, PartialEq, Default)]
pub struct AccessibilityActions {
    pub standard: u8,
    pub custom: Vec<std::sync::Arc<str>>,
}
impl AccessibilityActions {
    pub const ACTIVATE: u8 = 1;
    pub const INCREMENT: u8 = 2;
    pub const DECREMENT: u8 = 4;
}
