use crate::{
    protocol::{self, Command, Kind, Style as UiStyle},
    Error, Result,
};
use std::{
    collections::{HashMap, HashSet},
    sync::Arc,
};
use taffy::prelude::*;
use taffy::{Overflow, Point};

const MAX_NODES: usize = 100_000;
const MAX_DEPTH: usize = 256;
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
    #[cfg_attr(target_os = "windows", allow(dead_code))]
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
/// What one `Model::apply` changed. Consumers use it to keep the common case
/// (a few changed nodes) proportional to the change instead of the tree size.
#[derive(Clone, Default)]
pub(crate) struct Changes {
    /// Every node created, mutated or removed by the batch. Nodes outside this
    /// set still share their `Arc` with the previous model.
    pub(crate) ids: HashSet<u32>,
    /// Validate and resolve the whole tree (root changed or ambiguous parents).
    full: bool,
    /// A node was listed by two parents at some point; the parent index is rebuilt.
    ambiguous: bool,
    new_edges: Vec<(u32, u32)>,
    detached: Vec<u32>,
    created: Vec<u32>,
    paint: HashSet<u32>,
    z_changed: Vec<u32>,
    flow: Vec<u32>,
}

#[derive(Clone, Default)]
struct Model {
    nodes: im::HashMap<u32, Arc<Node>>,
    root: u32,
    last_id: u32,
    viewport: [f32; 2],
    font_revision: u64,
    /// Last assigned `Node::revision`.
    revision: u64,
    font_assets: im::HashMap<u32, crate::font_assets::FontAsset>,
    /// Child -> parent index. Exact whenever the model is committed.
    parents: im::HashMap<u32, u32>,
    /// Navigation, pages, bottom bars and desktop shells (validated every batch).
    special: im::OrdSet<u32>,
    /// Nodes with a layout observer revision.
    observers: im::OrdSet<u32>,
    changes: Changes,
    /// Application base flow inherited by the root: 1 LTR, 2 RTL.
    base_flow: u8,
}

/// Records the node an error refers to for crash diagnostics.
fn at(id: u32, error: Error) -> Error {
    crate::diagnostics::node(id);
    error
}

fn is_special(kind: Kind) -> bool {
    matches!(
        kind,
        Kind::Navigation
            | Kind::NavigationPage
            | Kind::BottomNavigationBar
            | Kind::DesktopNavigation
            | Kind::ModalHost
    )
}

impl Model {
    /// Navigation may be the window root, the first child of a window shell
    /// (OverlayHost wraps the app in a VStack), or the sole child of a desktop shell.
    fn hosts_window_navigation(&self, id: u32) -> bool {
        if id == self.root {
            return true;
        }
        let Some(root) = self.nodes.get(&self.root) else {
            return false;
        };
        if root.kind == Kind::DesktopNavigation && root.children.as_slice() == [id] {
            return true;
        }
        root.children.first() == Some(&id)
    }

    fn apply(&mut self, commands: &[Command<'_>]) -> Result<Changes> {
        self.changes = Changes::default();
        let start_root = self.root;
        let mut deleted = HashSet::new();
        let mut rich_changed = HashSet::new();
        let mut live = None;
        let mut accessibility_targets = Vec::new();
        for (index, command) in commands.iter().enumerate() {
            crate::diagnostics::command(index);
            if !matches!(command, Command::Delete(_)) && !deleted.is_empty() {
                self.finish_deletes(&deleted);
                deleted.clear();
                live = None;
            }
            match command {
                Command::Create(id, kind) => {
                    if *id <= self.last_id {
                        return Err(Error::Tree("IDs must increase and never be reused"));
                    }
                    if self.nodes.len() >= MAX_NODES {
                        return Err(Error::Tree("node limit exceeded"));
                    }
                    self.last_id = *id;
                    self.nodes.insert(
                        *id,
                        Arc::new(Node {
                            kind: *kind,
                            text: Arc::from(""),
                            style: UiStyle::default(),
                            layout: protocol::LayoutStyle::default(),
                            advanced_layout: protocol::AdvancedLayout::default(),
                            resolved_flow: 1,
                            extended_layout: protocol::ExtendedLayout::default(),
                            visual: protocol::VisualStyle::default(),
                            projection: [
                                1., 0., 0., 0., 0., 1., 0., 0., 0., 0., 1., 0., 0., 0., 0., 1.,
                            ],
                            gradient: None,
                            background_image: Arc::from([]),
                            background_fit: 1,
                            image_tint: None,
                            image_fit: 0,
                            font_revision: self.font_revision,
                            revision: 0,
                            font_asset: None,
                            font_axes: Arc::from([]),
                            text_runs: Arc::from([]),
                            enabled: true,
                            decoration: protocol::BoxDecoration::default(),
                            z_index: 0,
                            paint_children: vec![],
                            typography: protocol::TypographyStyle::default(),
                            behavior: protocol::LayoutBehavior::default(),
                            control: protocol::ControlProperties::default(),
                            image: Arc::from([]),
                            header: protocol::HeaderOptions::default(),
                            bottom_navigation: protocol::BottomNavigation::default(),
                            desktop_navigation: protocol::DesktopNavigation::default(),
                            text_input: protocol::TextInputOptions::default(),
                            contain_scroll: true,
                            scroll_axis: 0,
                            scroll_position: (0, 0., false),
                            layout_observer: 0,
                            virtual_list: false,
                            navigation_transition: 0,
                            navigation_duration: 0.18,
                            navigation_easing: 1,
                            platform_view: Arc::from(""),
                            modal: protocol::ModalOptions::default(),
                            back_intercept: false,
                            gestures: Default::default(),
                            refresh: Default::default(),
                            swipe_actions: Default::default(),
                            children: vec![],
                            widget: Default::default(),
                            mirror_in_rtl: false,
                            semantics: protocol::Semantics::default(),
                            accessibility_actions: protocol::AccessibilityActions::default(),
                        }),
                    );
                    if is_special(*kind) {
                        self.special.insert(*id);
                    }
                    self.changes.ids.insert(*id);
                    self.changes.created.push(*id);
                }
                Command::Text(id, text) => {
                    rich_changed.insert(*id);
                    let n = self.node_mut(*id)?;
                    if n.kind.is_container() && n.kind != Kind::NavigationPage {
                        return Err(Error::Tree("container cannot have text"));
                    }
                    n.text = Arc::from(*text);
                }
                Command::Scroll(id, contain) => {
                    let n = self.node_mut(*id)?;
                    if n.kind != Kind::ScrollView {
                        return Err(Error::Tree("scroll policy requires scroll node"));
                    }
                    n.contain_scroll = *contain;
                }
                Command::HeaderOpacity(id, opacity) => {
                    let n = self.node_mut(*id)?;
                    if !matches!(n.kind, Kind::NavigationPage | Kind::NavigationHeader) {
                        return Err(Error::Tree("header opacity requires navigation"));
                    }
                    n.header.opacity = *opacity;
                }
                Command::DesktopNavigation(id, sidebar) => {
                    let n = self.node_mut(*id)?;
                    if n.kind != Kind::DesktopNavigation {
                        return Err(Error::Tree("sidebar on incompatible node"));
                    }
                    n.desktop_navigation = sidebar.clone();
                }
                Command::BottomNavigation(id, tabs) => {
                    let n = self.node_mut(*id)?;
                    if n.kind != Kind::BottomNavigationBar {
                        return Err(Error::Tree("tabs on incompatible node"));
                    }
                    n.bottom_navigation = tabs.clone();
                }
                Command::Header(id, header) => {
                    let n = self.node_mut(*id)?;
                    if !matches!(n.kind, Kind::NavigationPage | Kind::NavigationHeader) {
                        return Err(Error::Tree("header requires a navigation page or toolbar"));
                    }
                    let opacity = n.header.opacity;
                    n.header = header.clone();
                    n.header.opacity = opacity;
                }
                Command::Style(id, style) => self.node_mut(*id)?.style = *style,
                Command::Children(id, children) => {
                    if let Some(missing) = children
                        .iter()
                        .find(|child| !self.nodes.contains_key(*child))
                    {
                        return Err(at(*missing, Error::Tree("missing child")));
                    }
                    let n = self.node_mut(*id)?;
                    if !n.kind.is_container() {
                        return Err(Error::Tree("leaf cannot have children"));
                    }
                    if n.children != *children {
                        let old = std::mem::replace(&mut n.children, children.clone());
                        self.relink(*id, &old, children);
                    }
                }
                Command::Root(id) => {
                    if *id != 0 && !self.nodes.contains_key(id) {
                        return Err(Error::Tree("missing root"));
                    }
                    self.root = *id;
                }
                Command::Delete(id) => {
                    if deleted.contains(id)
                        || *id == self.root
                        || self
                            .nodes
                            .get(id)
                            .ok_or(Error::Tree("unknown node ID"))?
                            .children
                            .iter()
                            .any(|child| !deleted.contains(child))
                    {
                        return Err(Error::Tree("delete requires non-root leaf"));
                    }
                    if self.attached(*id, &mut live)? {
                        return Err(Error::Tree("delete of attached node"));
                    }
                    // Defer physical unlinking until the end of the deletion run.
                    deleted.insert(*id);
                }
                Command::VirtualList(id) => {
                    let node = self.node_mut(*id)?;
                    if node.kind != Kind::ScrollView {
                        return Err(Error::Tree("virtual list requires ScrollView"));
                    }
                    node.virtual_list = true;
                }
                Command::ObserveLayout(id, revision) => {
                    self.node_mut(*id)?.layout_observer = *revision;
                    if *revision == 0 {
                        self.observers.remove(id);
                    } else {
                        self.observers.insert(*id);
                    }
                }
                Command::ScrollPosition(id, revision, offset, observe) => {
                    let n = self.node_mut(*id)?;
                    if n.kind != Kind::ScrollView {
                        return Err(Error::Tree("scroll position requires ScrollView"));
                    }
                    n.scroll_position = (*revision, *offset, *observe);
                }
                Command::TextInput(id, input) => {
                    let n = self.node_mut(*id)?;
                    if n.kind != Kind::TextField {
                        return Err(Error::Tree("text input options on incompatible node"));
                    }
                    n.text_input = *input;
                }
                Command::Control(id, control) => {
                    let n = self.node_mut(*id)?;
                    if !matches!(
                        n.kind,
                        Kind::TextField
                            | Kind::Switch
                            | Kind::Slider
                            | Kind::RadioButton
                            | Kind::Navigation
                    ) {
                        return Err(Error::Tree("control props on incompatible node"));
                    }
                    if n.kind == Kind::RadioButton && control.value != 0. && control.value != 1. {
                        return Err(Error::Tree("radio selection must be boolean"));
                    }
                    n.control = control.clone();
                }
                Command::Image(id, image) => {
                    let n = self.node_mut(*id)?;
                    if n.kind != Kind::Image {
                        return Err(Error::Tree("image data on incompatible node"));
                    }
                    n.image = Arc::from(*image);
                }
                Command::NativeControl(command) => {
                    use crate::native_controls::Target;
                    match command.target() {
                        Target::Mutate(id) => {
                            let n = self.node_mut(id)?;
                            crate::native_controls::apply(command, n.kind, &mut n.widget)
                                .map_err(|error| at(id, error))?;
                        }
                        Target::WebView(id) => {
                            if self.nodes.get(&id).is_none_or(|n| n.kind != Kind::WebView) {
                                return Err(at(id, Error::Tree("web command requires a web view")));
                            }
                        }
                        Target::Anchor(id) => {
                            if id != 0 && !self.nodes.contains_key(&id) {
                                return Err(at(id, Error::Tree("unknown dialog anchor")));
                            }
                        }
                        Target::None => (),
                    }
                }
                Command::PlatformView(id, name) => {
                    let n = self.node_mut(*id)?;
                    if n.kind != Kind::PlatformView {
                        return Err(Error::Tree("platform view type requires a platform view"));
                    }
                    n.platform_view = Arc::from(*name);
                }
                Command::Layout(id, layout) => {
                    let n = self.node_mut(*id)?;
                    let shrink = n.layout.shrink;
                    n.layout = *layout;
                    n.layout.shrink = shrink;
                }
                Command::BackgroundImage(id, fit, image) => {
                    let node = self.node_mut(*id)?;
                    if !node.kind.is_container() {
                        return Err(Error::Tree("background image requires a container"));
                    }
                    node.background_image = Arc::from(*image);
                    node.background_fit = *fit;
                }
                Command::ImageTint(id, tint) => {
                    let node = self.node_mut(*id)?;
                    if node.kind != Kind::Image {
                        return Err(Error::Tree("image tint requires an image"));
                    }
                    node.image_tint = *tint;
                }
                Command::ImageFit(id, fit) => {
                    let node = self.node_mut(*id)?;
                    if node.kind != Kind::Image {
                        return Err(Error::Tree("image fit requires an image"));
                    }
                    node.image_fit = *fit;
                }
                Command::RegisterFont(key, asset) => {
                    if self.font_assets.contains_key(key) {
                        return Err(Error::Tree("font registration key already exists"));
                    }
                    if self.font_assets.len() >= 64
                        || self
                            .font_assets
                            .values()
                            .map(|font| font.data.len())
                            .sum::<usize>()
                            + asset.data.len()
                            > 32 * 1024 * 1024
                    {
                        return Err(Error::Tree("font registration budget exceeded"));
                    }
                    self.font_assets.insert(*key, asset.clone());
                }
                Command::FontReference(id, key) => {
                    let asset = self
                        .font_assets
                        .get(key)
                        .cloned()
                        .ok_or(Error::Tree("unknown font registration key"))?;
                    let node = self.node_mut(*id)?;
                    if !matches!(
                        node.kind,
                        Kind::Text | Kind::Button | Kind::TextField | Kind::RadioButton
                    ) {
                        return Err(Error::Tree("font reference requires textual control"));
                    }
                    node.font_asset = Some(asset);
                }
                Command::FontSource(id, asset) => {
                    let node = self.node_mut(*id)?;
                    if !matches!(
                        node.kind,
                        Kind::Text | Kind::Button | Kind::TextField | Kind::RadioButton
                    ) {
                        return Err(Error::Tree("font source requires textual control"));
                    }
                    node.font_asset = asset.clone();
                }
                Command::FontVariations(id, axes) => {
                    let node = self.node_mut(*id)?;
                    if !matches!(
                        node.kind,
                        Kind::Text | Kind::Button | Kind::TextField | Kind::RadioButton
                    ) {
                        return Err(Error::Tree("font axes require a textual control"));
                    }
                    node.font_axes = Arc::from(axes.clone());
                }
                Command::TextRuns(id, runs) => {
                    rich_changed.insert(*id);
                    let node = self.node_mut(*id)?;
                    if node.kind != Kind::Text {
                        return Err(Error::Tree("text runs require Text"));
                    }
                    node.text_runs = Arc::from(runs.clone());
                }
                Command::Enabled(id, value) => {
                    let node = self.node_mut(*id)?;
                    if !matches!(
                        node.kind,
                        Kind::Button
                            | Kind::TextField
                            | Kind::Switch
                            | Kind::Slider
                            | Kind::RadioButton
                            | Kind::BottomNavigationBar
                            | Kind::DesktopNavigation
                    ) {
                        return Err(Error::Tree("enabled requires interactive control"));
                    }
                    node.enabled = *value;
                }
                Command::BoxDecoration(id, value) => self.node_mut(*id)?.decoration = *value,
                Command::ZIndex(id, value) => {
                    self.node_mut(*id)?.z_index = *value;
                    self.changes.z_changed.push(*id);
                }
                Command::Gradient(id, gradient) => {
                    let node = self.node_mut(*id)?;
                    if !node.kind.is_container() {
                        return Err(Error::Tree("gradient requires a container"));
                    }
                    node.gradient = gradient.clone();
                }
                Command::AdvancedLayout(id, style) => {
                    self.node_mut(*id)?.advanced_layout = style.clone();
                    self.changes.flow.push(*id);
                }
                Command::LayoutBehavior(id, style) => self.node_mut(*id)?.behavior = *style,
                Command::Typography(id, style) => self.node_mut(*id)?.typography = style.clone(),
                Command::Projection(id, matrix) => self.node_mut(*id)?.projection = *matrix,
                Command::Visual(id, style) => self.node_mut(*id)?.visual = *style,
                Command::ExtendedLayout(id, layout) => {
                    self.node_mut(*id)?.extended_layout = *layout
                }
                Command::FlexShrink(id, shrink) => self.node_mut(*id)?.layout.shrink = *shrink,
                Command::ScrollAxis(id, axis) => {
                    let n = self.node_mut(*id)?;
                    if n.kind != Kind::ScrollView {
                        return Err(Error::Tree("scroll axis requires scroll node"));
                    }
                    n.scroll_axis = *axis;
                }
                Command::NavigationTransition(id, kind, duration, easing) => {
                    let n = self.node_mut(*id)?;
                    if n.kind != Kind::Navigation {
                        return Err(Error::Tree("transition requires navigation"));
                    }
                    n.navigation_transition = *kind;
                    n.navigation_duration = *duration;
                    n.navigation_easing = *easing;
                }
                Command::Viewport(viewport) => self.viewport = *viewport,
                Command::Semantics(id, semantics) => {
                    self.node_mut(*id)?.semantics = semantics.clone()
                }
                Command::AccessibilityActions(id, actions) => {
                    self.node_mut(*id)?.accessibility_actions = actions.clone()
                }
                Command::Announce(id, ..) => {
                    if *id != 0 {
                        accessibility_targets.push(*id);
                    }
                }
                Command::AccessibilityFocus(id) => accessibility_targets.push(*id),
                Command::Modal(id, options) => {
                    let n = self.node_mut(*id)?;
                    if n.kind != Kind::ModalHost {
                        return Err(Error::Tree("modal options require a modal host"));
                    }
                    n.modal = options.clone();
                }
                Command::BackInterception(id, intercept) => {
                    let n = self.node_mut(*id)?;
                    if n.kind != Kind::Navigation {
                        return Err(Error::Tree("back interception requires navigation"));
                    }
                    n.back_intercept = *intercept;
                }
                Command::Gestures(id, gestures) => self.node_mut(*id)?.gestures = *gestures,
                Command::Refresh(id, refresh) => {
                    let n = self.node_mut(*id)?;
                    if n.kind != Kind::ScrollView {
                        return Err(Error::Tree("refresh control requires ScrollView"));
                    }
                    n.refresh = *refresh;
                }
                Command::SwipeActions(id, actions) => {
                    let n = self.node_mut(*id)?;
                    if matches!(
                        n.kind,
                        Kind::ScrollView
                            | Kind::Navigation
                            | Kind::NavigationPage
                            | Kind::NavigationHeader
                            | Kind::BottomNavigationBar
                            | Kind::DesktopNavigation
                    ) {
                        return Err(Error::Tree("swipe actions on incompatible node"));
                    }
                    n.swipe_actions = Arc::new(actions.clone());
                }
                Command::LayoutDirection(0, direction) => {
                    self.base_flow = if *direction == 2 { 2 } else { 1 };
                    if self.root != 0 {
                        self.changes.flow.push(self.root);
                    }
                }
                Command::LayoutDirection(id, direction) => {
                    self.node_mut(*id)?.advanced_layout.flow = *direction;
                    self.changes.flow.push(*id);
                }
                Command::MirrorInRtl(id, mirror) => {
                    let node = self.node_mut(*id)?;
                    if !matches!(node.kind, Kind::Image | Kind::Icon) {
                        return Err(Error::Tree("RTL mirroring requires an image or icon"));
                    }
                    node.mirror_in_rtl = *mirror;
                }
            }
        }
        crate::diagnostics::commands_done();
        self.finish_deletes(&deleted);
        if accessibility_targets
            .iter()
            .any(|id| !self.nodes.contains_key(id))
        {
            return Err(Error::Tree("accessibility request targets a missing node"));
        }
        if self.root != start_root {
            self.changes.full = true;
        }
        // Navigation-shaped nodes are few; validate all of them because their
        // rules depend on the root and on sibling kinds.
        for id in &self.special {
            let node = &self.nodes[id];
            if node.kind == Kind::DesktopNavigation
                && (node.children.len() != 1
                    || !(180. ..=1000.).contains(&node.desktop_navigation.width)
                    || node.desktop_navigation.selected < -1
                    || node.desktop_navigation.selected
                        >= node.desktop_navigation.items.len() as i32)
            {
                return Err(at(*id, Error::Tree("invalid desktop navigation")));
            }
            if node.kind == Kind::BottomNavigationBar
                && (!(2..=5).contains(&node.bottom_navigation.items.len())
                    || node.bottom_navigation.selected >= node.bottom_navigation.items.len())
            {
                return Err(at(*id, Error::Tree("invalid bottom navigation")));
            }
            if node.kind == Kind::Navigation
                && (!self.hosts_window_navigation(*id)
                    || node.children.is_empty()
                    || node.control.value < 1.
                    || node.control.focus_revision > 2
                    || node.control.value.fract() != 0.
                    || node.control.value as usize > node.children.len()
                    || node
                        .children
                        .iter()
                        .any(|child| self.nodes[child].kind != Kind::NavigationPage))
            {
                return Err(at(*id, Error::Tree("invalid navigation root")));
            }
            // A modal host owns exactly one content subtree and is presented by
            // the platform above its owner; it can never be the window root.
            if node.kind == Kind::ModalHost
                && (node.children.len() != 1
                    || *id == self.root
                    || (node.modal.style == 1 && node.modal.detents.is_empty()))
            {
                return Err(at(*id, Error::Tree("invalid modal host")));
            }
        }
        // A registered family can change how every node naming it resolves, so
        // only those nodes are re-measured; other typography stays cached.
        let families: Vec<Arc<str>> = commands
            .iter()
            .filter_map(|c| match c {
                Command::FontSource(_, Some(asset)) | Command::RegisterFont(_, asset) => {
                    Some(asset.family.clone())
                }
                _ => None,
            })
            .collect();
        if !families.is_empty() {
            self.font_revision = self
                .font_revision
                .checked_add(1)
                .ok_or(Error::Tree("font revision overflow"))?;
            let uses = |family: &str| families.iter().any(|f| f.eq_ignore_ascii_case(family));
            let ids: Vec<_> = self
                .nodes
                .iter()
                .filter(|(_, n)| {
                    uses(&n.typography.family)
                        || n.text_runs.iter().any(|run| uses(&run.family))
                        || n.font_asset.as_ref().is_some_and(|a| uses(&a.family))
                })
                .map(|(id, _)| *id)
                .collect();
            let revision = self.font_revision;
            for id in ids {
                self.node_mut(id)?.font_revision = revision;
            }
        }
        for id in &self.changes.ids {
            let Some(node) = self.nodes.get(id) else {
                continue;
            };
            if let Some(asset) = &node.font_asset {
                if !asset.family.eq_ignore_ascii_case(&node.typography.family) {
                    return Err(at(
                        *id,
                        Error::Tree("font source and typography families differ"),
                    ));
                }
            }
        }
        for id in rich_changed {
            let Some(node) = self.nodes.get(&id) else {
                continue;
            };
            if !node.text_runs.is_empty()
                && node
                    .text_runs
                    .iter()
                    .map(|r| r.text.as_str())
                    .collect::<String>()
                    != node.text.as_ref()
            {
                return Err(at(id, Error::Tree("text runs must match node text")));
            }
        }
        if self.changes.full {
            self.resolve_all()?;
        } else {
            self.resolve_changed()?;
        }
        let mut changed: Vec<u32> = self
            .changes
            .ids
            .iter()
            .copied()
            .filter(|id| self.nodes.contains_key(id))
            .collect();
        changed.sort_unstable();
        for id in changed {
            self.revision += 1;
            let revision = self.revision;
            // Already unique in this candidate model: no additional clone.
            Arc::make_mut(self.nodes.get_mut(&id).unwrap()).revision = revision;
        }
        Ok(std::mem::take(&mut self.changes))
    }

    /// Keeps the child -> parent index exact for one `Children` command.
    fn relink(&mut self, parent: u32, old: &[u32], new: &[u32]) {
        self.changes.paint.insert(parent);
        let mut listed = HashSet::with_capacity(new.len());
        for child in new {
            if !listed.insert(*child) {
                self.changes.ambiguous = true;
                self.changes.full = true;
            }
        }
        let previous: HashSet<u32> = old.iter().copied().collect();
        for child in old {
            if !listed.contains(child) && self.parents.get(child) == Some(&parent) {
                self.parents.remove(child);
                self.changes.detached.push(*child);
            }
        }
        for child in new {
            if previous.contains(child) {
                continue;
            }
            if self.parents.get(child).is_some_and(|p| *p != parent) {
                // Listed by two parents (possibly transiently). Fall back to a
                // full scan; the old parent still lists it.
                self.changes.ambiguous = true;
                self.changes.full = true;
            }
            self.parents.insert(*child, parent);
            self.changes.new_edges.push((parent, *child));
        }
    }

    /// Whether `id` is currently reachable from the root.
    fn attached(&self, id: u32, live: &mut Option<HashSet<u32>>) -> Result<bool> {
        if self.changes.ambiguous {
            if live.is_none() {
                *live = Some(self.reachable()?);
            }
            return Ok(live.as_ref().unwrap().contains(&id));
        }
        let mut current = id;
        for _ in 0..=MAX_DEPTH + 1 {
            if current == self.root {
                return Ok(true);
            }
            match self.parents.get(&current) {
                Some(parent) => current = *parent,
                None => return Ok(false),
            }
        }
        Err(at(id, Error::Tree("depth limit exceeded")))
    }

    fn finish_deletes(&mut self, deleted: &HashSet<u32>) {
        if deleted.is_empty() {
            return;
        }
        for id in deleted {
            self.nodes.remove(id);
            self.special.remove(id);
            self.observers.remove(id);
            self.changes.ids.insert(*id);
        }
        let parents: HashSet<u32> = if self.changes.ambiguous {
            self.nodes
                .iter()
                .filter(|(_, node)| node.children.iter().any(|id| deleted.contains(id)))
                .map(|(id, _)| *id)
                .collect()
        } else {
            deleted
                .iter()
                .filter_map(|id| self.parents.get(id).copied())
                .filter(|parent| self.nodes.contains_key(parent))
                .collect()
        };
        for id in deleted {
            self.parents.remove(id);
        }
        for id in parents {
            self.changes.ids.insert(id);
            self.changes.paint.insert(id);
            Arc::make_mut(self.nodes.get_mut(&id).unwrap())
                .children
                .retain(|id| !deleted.contains(id));
        }
    }

    fn node_mut(&mut self, id: u32) -> Result<&mut Node> {
        let node = self
            .nodes
            .get_mut(&id)
            .ok_or_else(|| at(id, Error::Tree("unknown node ID")))?;
        self.changes.ids.insert(id);
        Ok(Arc::make_mut(node))
    }

    fn reachable(&self) -> Result<HashSet<u32>> {
        let mut seen = HashSet::with_capacity(self.nodes.len());
        let mut pending = if self.root == 0 {
            vec![]
        } else {
            vec![(self.root, 0)]
        };
        while let Some((id, depth)) = pending.pop() {
            if depth > MAX_DEPTH {
                return Err(at(id, Error::Tree("depth limit exceeded")));
            }
            if !seen.insert(id) {
                return Err(at(id, Error::Tree("cycle or duplicate parent")));
            }
            let n = self
                .nodes
                .get(&id)
                .ok_or_else(|| at(id, Error::Tree("missing node")))?;
            pending.extend(n.children.iter().map(|child| (*child, depth + 1)));
        }
        Ok(seen)
    }

    /// Whole-tree validation, parent index, writing direction and paint order.
    /// Used when the root changes or a node was listed by two parents.
    fn resolve_all(&mut self) -> Result<()> {
        if self.reachable()?.len() != self.nodes.len() {
            return Err(Error::Tree("unreachable nodes"));
        }
        let mut parents = im::HashMap::new();
        for (id, node) in &self.nodes {
            for child in &node.children {
                parents.insert(*child, *id);
            }
        }
        self.parents = parents;
        let mut pending = if self.root == 0 {
            vec![]
        } else {
            vec![(self.root, self.base_flow.max(1))]
        };
        while let Some((id, inherited)) = pending.pop() {
            let node = &self.nodes[&id];
            let flow = if node.advanced_layout.flow == 0 {
                inherited
            } else {
                node.advanced_layout.flow
            };
            pending.extend(node.children.iter().map(|child| (*child, flow)));
            let flow_changed = node.resolved_flow != flow;
            if let Some(painting) = self.paint_order(id)? {
                self.node_mut(id)?.paint_children = painting;
            }
            if flow_changed {
                self.node_mut(id)?.resolved_flow = flow;
            }
        }
        Ok(())
    }

    /// Paint order for `id`, or `None` when unchanged.
    fn paint_order(&self, id: u32) -> Result<Option<Vec<u32>>> {
        let node = &self.nodes[&id];
        if node.kind == Kind::Navigation
            && node.children.iter().any(|id| self.nodes[id].z_index != 0)
        {
            return Err(at(
                id,
                Error::Tree("navigation pages cannot override stack order"),
            ));
        }
        if node.children.iter().all(|id| self.nodes[id].z_index == 0) {
            // Stable sort of equal keys is the identity.
            return Ok((node.paint_children != node.children).then(|| node.children.clone()));
        }
        let mut painting = node.children.clone();
        painting.sort_by_key(|id| self.nodes[id].z_index);
        Ok((painting != node.paint_children).then_some(painting))
    }

    /// Depth of an attached node (root is 0).
    fn depth(&self, id: u32) -> Result<usize> {
        let mut depth = 0;
        let mut current = id;
        while current != self.root {
            current = *self
                .parents
                .get(&current)
                .ok_or_else(|| at(current, Error::Tree("unreachable nodes")))?;
            depth += 1;
            if depth > MAX_DEPTH {
                return Err(at(id, Error::Tree("depth limit exceeded")));
            }
        }
        Ok(depth)
    }

    /// Validates and resolves only what this batch touched. The committed tree
    /// was valid, so every new cycle, orphan or depth overflow involves a
    /// created node, a detached node or a new parent/child edge.
    fn resolve_changed(&mut self) -> Result<()> {
        let root = self.root;
        for id in self.changes.created.iter().chain(&self.changes.detached) {
            if *id != root && self.nodes.contains_key(id) && !self.parents.contains_key(id) {
                return Err(at(*id, Error::Tree("unreachable nodes")));
            }
        }
        let mut moved = Vec::new();
        for (parent, child) in &self.changes.new_edges {
            if self.parents.get(child) != Some(parent) || !self.nodes.contains_key(child) {
                continue;
            }
            let mut depth = 1;
            let mut current = *parent;
            loop {
                if current == *child {
                    return Err(at(*child, Error::Tree("cycle or duplicate parent")));
                }
                if current == root {
                    break;
                }
                current = *self
                    .parents
                    .get(&current)
                    .ok_or_else(|| at(current, Error::Tree("unreachable nodes")))?;
                depth += 1;
                if depth > MAX_DEPTH {
                    return Err(at(*child, Error::Tree("depth limit exceeded")));
                }
            }
            moved.push((depth, *child));
        }
        moved.sort_unstable();
        moved.dedup();
        // Moved or created subtrees may now be deeper than the limit.
        let mut visited = HashSet::new();
        for (depth, child) in &moved {
            let mut pending = vec![(*child, *depth)];
            while let Some((id, depth)) = pending.pop() {
                if depth > MAX_DEPTH {
                    return Err(at(id, Error::Tree("depth limit exceeded")));
                }
                if !visited.insert(id) {
                    continue;
                }
                pending.extend(self.nodes[&id].children.iter().map(|c| (*c, depth + 1)));
            }
        }
        let mut paint = std::mem::take(&mut self.changes.paint);
        for id in &self.changes.z_changed {
            if let Some(parent) = self.parents.get(id) {
                paint.insert(*parent);
            }
        }
        for id in paint {
            if !self.nodes.contains_key(&id) {
                continue;
            }
            if let Some(painting) = self.paint_order(id)? {
                self.node_mut(id)?.paint_children = painting;
            }
        }
        // Writing direction is inherited: re-resolve from the shallowest
        // changed node down, stopping wherever the resolved value is unchanged.
        let mut flow_roots = moved;
        for id in std::mem::take(&mut self.changes.flow) {
            if self.nodes.contains_key(&id) {
                flow_roots.push((self.depth(id)?, id));
            }
        }
        flow_roots.sort_unstable();
        flow_roots.dedup();
        for (_, id) in flow_roots {
            let inherited = self
                .parents
                .get(&id)
                .map_or(self.base_flow.max(1), |parent| {
                    self.nodes[parent].resolved_flow
                });
            let mut pending = vec![(id, inherited)];
            while let Some((id, inherited)) = pending.pop() {
                let node = &self.nodes[&id];
                let flow = if node.advanced_layout.flow == 0 {
                    inherited
                } else {
                    node.advanced_layout.flow
                };
                if node.resolved_flow != flow {
                    pending.extend(node.children.iter().map(|child| (*child, flow)));
                    self.node_mut(id)?.resolved_flow = flow;
                }
            }
        }
        Ok(())
    }
}

/// The Step 4 platform measures native leaf CONTENT only, excluding protocol
/// padding (Taffy adds that exactly once). Respect known dimensions and available
/// content width when measuring multiline text. No video/pixel buffers enter here.
pub trait Measure {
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

/// Everything outside the node itself that shapes a node's Taffy style. When it
/// matches the context a tree was built with, only changed nodes are restyled.
#[derive(Clone, Debug, PartialEq)]
struct LayoutContext {
    viewport: [f32; 2],
    root: u32,
    bottom_safe_area: f32,
    root_owns_bottom: bool,
    bar_height: f32,
    scrollbar_width: f32,
    navigation_viewport: [f32; 2],
    /// (page or page child, bottom inset, subtract navigation bar).
    pages: Vec<(u32, f32, bool)>,
}

/// One committed layout generation.
struct Generation {
    model: Model,
    tree: TaffyTree<u32>,
    ids: HashMap<u32, NodeId>,
    context: Option<LayoutContext>,
    /// Nodes changed between this generation and the active one.
    delta: HashSet<u32>,
}

pub struct Engine {
    model: Model,
    tree: TaffyTree<u32>,
    ids: HashMap<u32, NodeId>,
    context: Option<LayoutContext>,
    measure: Box<dyn Measure>,
    spare: Option<Generation>,
    /// Nodes changed by presentation-only commits since the active layout.
    dirty_since_layout: HashSet<u32>,
    reported_layouts: HashMap<u32, (u32, f32, f32)>,
    /// Committed imperative requests (dialogs, scripts) awaiting presentation.
    actions: Vec<crate::native_controls::Action>,
    /// Native text sizes by immutable node state and Taffy's exact query. The two
    /// layout generations ask identical questions about a node; only the first
    /// reaches the platform. A changed node is a new `Arc`, so entries never go stale.
    text_sizes: HashMap<u32, TextSizes>,
    #[cfg(test)]
    pub(crate) layout_passes: usize,
}
type TextQuery = (Size<Option<f32>>, Size<AvailableSpace>);
struct TextSizes {
    node: Arc<Node>,
    sizes: Vec<(TextQuery, Size<f32>)>,
}
impl Engine {
    pub fn new(measure: Box<dyn Measure>) -> Self {
        let mut tree = TaffyTree::new();
        // Logical coordinates: pixel snapping belongs to the native display scale.
        tree.disable_rounding();
        Self {
            model: Model::default(),
            tree,
            ids: HashMap::new(),
            context: None,
            measure,
            spare: None,
            dirty_since_layout: HashSet::new(),
            reported_layouts: HashMap::new(),
            actions: Vec::new(),
            text_sizes: HashMap::new(),
            #[cfg(test)]
            layout_passes: 0,
        }
    }
    pub fn node(&self, id: u32) -> Option<&Node> {
        self.model.nodes.get(&id).map(Arc::as_ref)
    }
    /// Active committed nodes; iteration order is unspecified.
    pub fn nodes(&self) -> impl Iterator<Item = (u32, &Node)> {
        self.model
            .nodes
            .iter()
            .map(|(id, node)| (*id, node.as_ref()))
    }
    pub fn root(&self) -> u32 {
        self.model.root
    }

    /// Window-level navigation, including OverlayHost wrapping it as the first child.
    pub fn window_navigation(&self) -> Option<&Node> {
        let root = self.node(self.root())?;
        if root.kind == Kind::Navigation {
            return Some(root);
        }
        root.children
            .first()
            .and_then(|id| self.node(*id))
            .filter(|node| node.kind == Kind::Navigation)
    }
    /// Background the platform paints behind the root (window, safe areas).
    /// Framework wrappers such as OverlayHost are transparent, so this is the
    /// first opaque background along the root's first-child chain.
    pub fn window_background(&self) -> [u8; 4] {
        let mut node = self.node(self.root());
        for _ in 0..8 {
            let Some(current) = node else { break };
            if current.style.background[3] == 255 {
                return current.style.background;
            }
            node = current.children.first().and_then(|id| self.node(*id));
        }
        self.node(self.root())
            .map_or([0; 4], |root| root.style.background)
    }
    /// Parent of an attached node; `None` for the root and unknown IDs.
    pub fn parent(&self, id: u32) -> Option<u32> {
        self.model.parents.get(&id).copied()
    }
    /// Application base flow inherited by the root (1 LTR, 2 RTL).
    pub fn base_direction(&self) -> u8 {
        self.model.base_flow.max(1)
    }
    /// O(1) shared presentation snapshot. Unchanged payloads are never deep-cloned.
    pub(crate) fn presentation_nodes(&self) -> im::HashMap<u32, Arc<Node>> {
        self.model.nodes.clone()
    }
    /// Drains committed imperative requests in batch order. Presentation
    /// adapters call this after syncing views, so anchors and web views exist.
    pub fn take_actions(&mut self) -> Vec<crate::native_controls::Action> {
        std::mem::take(&mut self.actions)
    }
    fn queue_actions(&mut self, actions: Vec<crate::native_controls::Action>) {
        // Renderers that never drain (e.g. the Skia layout session) stay bounded;
        // managed callers recover dropped requests through their timeouts.
        const LIMIT: usize = 256;
        self.actions.extend(actions);
        if self.actions.len() > LIMIT {
            let excess = self.actions.len() - LIMIT;
            self.actions.drain(..excess);
        }
    }
    pub fn node_count(&self) -> usize {
        self.model.nodes.len()
    }
    /// Enqueue committed geometry before presentation scroll events. No managed callback
    /// runs until the native flush returns successfully. Deduplicated across commits.
    pub(crate) fn report_layouts(&mut self) -> Result<()> {
        let mut current = HashMap::new();
        for id in &self.model.observers {
            let node = &self.model.nodes[id];
            let frame = self.frame(*id)?;
            let value = (node.layout_observer, frame.width, frame.height);
            if self.reported_layouts.get(id) != Some(&value) {
                crate::events::emit(
                    *id,
                    11,
                    frame.height,
                    format!("{}:{}", node.layout_observer, frame.width),
                );
            }
            current.insert(*id, value);
        }
        self.reported_layouts = current;
        Ok(())
    }
    pub fn frame(&self, id: u32) -> Result<Frame> {
        let id = self
            .ids
            .get(&id)
            .ok_or_else(|| at(id, Error::Tree("unknown frame ID")))?;
        let layout = self.tree.layout(*id)?;
        Ok(Frame {
            x: layout.location.x,
            y: layout.location.y,
            width: layout.size.width,
            height: layout.size.height,
        })
    }
    fn layout_context(&mut self, model: &Model) -> LayoutContext {
        let bottom_safe_area = self.measure.bottom_safe_area();
        let mut has_navigation = false;
        let mut root_owns_bottom = false;
        let mut pages_with_bar = HashSet::new();
        for id in &model.special {
            match model.nodes[id].kind {
                Kind::Navigation => has_navigation = true,
                Kind::BottomNavigationBar => {
                    root_owns_bottom = true;
                    let mut current = *id;
                    while let Some(parent) = model.parents.get(&current) {
                        if model.nodes[parent].kind == Kind::NavigationPage {
                            pages_with_bar.insert(*parent);
                        }
                        current = *parent;
                    }
                }
                _ => {}
            }
        }
        let mut pages = vec![];
        for id in &model.special {
            let node = &model.nodes[id];
            if node.kind != Kind::NavigationPage {
                continue;
            }
            let inset = if bottom_safe_area == 0. || pages_with_bar.contains(id) {
                0.
            } else {
                bottom_safe_area
            };
            let scroll_root = node
                .children
                .first()
                .and_then(|id| model.nodes.get(id))
                .is_some_and(|child| child.kind == Kind::ScrollView);
            let subtract_bar = node.header.visible
                && !scroll_root
                && !node.header.large_title
                && node.header.opacity == 1.;
            pages.push((*id, inset, subtract_bar));
            pages.extend(
                node.children
                    .iter()
                    .map(|child| (*child, inset, subtract_bar)),
            );
        }
        // A desktop shell can own a single navigation host. Its reserved pane
        // is outside the page viewport; pages must not be sized to the OS window.
        let navigation_viewport = model
            .nodes
            .get(&model.root)
            .filter(|root| root.kind == Kind::DesktopNavigation)
            .map(|root| {
                let [left, top, right, bottom] = root.padding();
                [
                    (model.viewport[0] - left - right).max(0.),
                    (model.viewport[1] - top - bottom).max(0.),
                ]
            })
            .unwrap_or(model.viewport);
        LayoutContext {
            viewport: model.viewport,
            root: model.root,
            bottom_safe_area,
            root_owns_bottom,
            bar_height: if has_navigation {
                self.measure.navigation_bar_height(model.viewport[0])
            } else {
                0.
            },
            scrollbar_width: self.measure.scrollbar_width(),
            navigation_viewport,
            pages,
        }
    }
    /// Parses borrowed bytes, validates a candidate, and commits only a fully
    /// laid-out tree. Old state survives errors. The native measurer must not
    /// perform presentation mutations; those belong after successful commit.
    pub fn flush(&mut self, bytes: &[u8]) -> Result<()> {
        crate::diagnostics::reset();
        let commands = protocol::parse(bytes)?;
        self.commit(&commands)?;
        crate::accessibility::queue_requests(&commands);
        Ok(())
    }
    fn commit(&mut self, commands: &[Command<'_>]) -> Result<()> {
        let actions: Vec<_> = commands
            .iter()
            .filter_map(|command| match command {
                Command::NativeControl(control) => control.action(),
                _ => None,
            })
            .collect();
        let mut model = self.model.clone();
        let changes = model.apply(commands).inspect_err(|_| {
            crate::diagnostics::describe_command(commands);
        })?;
        let changed = &changes.ids;
        for id in changed {
            let Some(node) = model.nodes.get(id) else {
                continue;
            };
            let old = self.model.nodes.get(id);
            if node.virtual_list {
                if node.scroll_axis != 0
                    || node.children.len() != 1
                    || model
                        .nodes
                        .get(&node.children[0])
                        .is_none_or(|n| n.kind != Kind::VStack)
                {
                    return Err(at(
                        *id,
                        Error::Tree(
                            "virtual list requires vertical scrolling and one VStack document",
                        ),
                    ));
                }
                if old.is_some_and(|old| !old.virtual_list) {
                    return Err(at(
                        *id,
                        Error::Tree("changing scroll backend requires a new node"),
                    ));
                }
            }
            if node.kind == Kind::TextField
                && old.is_some_and(|old| old.text_input.multiline() != node.text_input.multiline())
            {
                return Err(at(
                    *id,
                    Error::Tree("changing multiline mode requires a new text field node"),
                ));
            }
            if old.is_none_or(|old| !Arc::ptr_eq(old, node)) {
                self.measure
                    .validate_style(node)
                    .map_err(|error| at(*id, error))?;
            }
        }
        // Background assets do not participate in layout, but decoding must still be transactional.
        for id in changed {
            let Some(node) = model.nodes.get(id) else {
                continue;
            };
            if !node.background_image.is_empty()
                && self
                    .model
                    .nodes
                    .get(id)
                    .is_none_or(|old| old.background_image != node.background_image)
            {
                self.measure
                    .measure(&node.background_asset(), UNKNOWN, MAX_CONTENT)
                    .map_err(|error| at(*id, error))?;
            }
        }
        // Presentation-only commits keep the active layout and the spare's
        // original baseline paired. A later geometry batch still reconciles
        // against the generation that actually produced that spare tree.
        let needs_layout = commands.iter().any(|command| match command {
            Command::Scroll(..)
            | Command::Projection(..)
            | Command::Visual(..)
            | Command::Gradient(..)
            | Command::ZIndex(..)
            | Command::ImageFit(..)
            | Command::ImageTint(..)
            | Command::BackgroundImage(..)
            | Command::BoxDecoration(..)
            | Command::Enabled(..)
            | Command::NavigationTransition(..)
            | Command::BottomNavigation(..)
            | Command::DesktopNavigation(..)
            | Command::ScrollPosition(..)
            | Command::ObserveLayout(..)
            | Command::VirtualList(..)
            | Command::PlatformView(..)
            | Command::Semantics(..)
            | Command::AccessibilityActions(..)
            | Command::Announce(..)
            | Command::AccessibilityFocus(..)
            | Command::Modal(..)
            | Command::BackInterception(..)
            | Command::Gestures(..)
            | Command::Refresh(..)
            | Command::SwipeActions(..) => false,
            Command::NativeControl(command) => command.affects_layout(),
            Command::Control(id, _) => {
                let old = self.model.nodes.get(id);
                let new = model.nodes.get(id);
                match (old, new) {
                    (Some(old), Some(new)) => {
                        new.kind == Kind::TextField
                            && old.control.placeholder != new.control.placeholder
                    }
                    _ => true,
                }
            }
            Command::HeaderOpacity(id, _) => {
                match (self.model.nodes.get(id), model.nodes.get(id)) {
                    (Some(old), Some(new)) => {
                        new.kind == Kind::NavigationPage
                            && (old.header.opacity == 1.) != (new.header.opacity == 1.)
                    }
                    _ => true,
                }
            }
            // Header visibility/title mode and native metrics can change page
            // geometry. Keep these conservative until metrics are explicit.
            _ => true,
        });
        if !needs_layout {
            self.model = model;
            self.dirty_since_layout.extend(changes.ids);
            self.queue_actions(actions);
            crate::mark_committed();
            return Ok(());
        }
        // Fixed-size image nodes may bypass Taffy's measurement callback. Decode
        // changed assets before commit so invalid data cannot reach presentation.
        for id in changed {
            let Some(node) = model.nodes.get(id) else {
                continue;
            };
            if matches!(node.kind, Kind::Image | Kind::Icon)
                && self
                    .model
                    .nodes
                    .get(id)
                    .is_none_or(|old| old.image != node.image || old.text != node.text)
            {
                self.measure
                    .measure(node, UNKNOWN, MAX_CONTENT)
                    .map_err(|error| at(*id, error))?;
            }
        }
        // Nodes whose committed state differs from the active layout's model.
        let mut since_active = changes.ids.clone();
        since_active.extend(self.dirty_since_layout.iter().copied());
        // Two committed layout generations alternate. A failed candidate is
        // discarded; the active tree remains intact and seeds the next attempt.
        let Generation {
            model: baseline,
            mut tree,
            mut ids,
            context: baseline_context,
            delta: mut since_baseline,
        } = self.spare.take().unwrap_or_else(|| Generation {
            model: self.model.clone(),
            tree: self.tree.clone(),
            ids: self.ids.clone(),
            context: self.context.clone(),
            delta: HashSet::new(),
        });
        since_baseline.extend(since_active.iter().copied());
        #[cfg(debug_assertions)]
        {
            for (id, node) in &model.nodes {
                debug_assert!(
                    since_baseline.contains(id)
                        || baseline
                            .nodes
                            .get(id)
                            .is_some_and(|old| Arc::ptr_eq(old, node)),
                    "untracked change to node {id}"
                );
            }
            for id in baseline.nodes.keys() {
                debug_assert!(model.nodes.contains_key(id) || since_baseline.contains(id));
            }
        }
        // Unlink removed hierarchies first, before reparenting/removing Taffy IDs.
        for id in &since_baseline {
            let Some(old) = baseline.nodes.get(id) else {
                continue;
            };
            if model
                .nodes
                .get(id)
                .is_none_or(|new| new.children != old.children)
            {
                tree.set_children(ids[id], &[])?;
            }
        }
        for id in &since_baseline {
            if baseline.nodes.contains_key(id) && !model.nodes.contains_key(id) {
                tree.remove(ids.remove(id).unwrap())?;
            }
        }
        // Scroll pages fill the navigation viewport. UIKit animates their
        // adjusted content inset together with large/inline header transitions.
        // Subtracting a static bar height here gives the two pages incompatible
        // geometry while the native header is still animating.
        let context = self.layout_context(&model);
        let mut page_bottom_insets = HashMap::new();
        let mut page_content = HashMap::new();
        for (id, inset, subtract) in &context.pages {
            page_bottom_insets.insert(*id, *inset);
            page_content.insert(*id, *subtract);
        }
        let restyle_all = baseline_context.as_ref() != Some(&context);
        let targets: Vec<u32> = if restyle_all {
            model.nodes.keys().copied().collect()
        } else {
            since_baseline
                .iter()
                .copied()
                .filter(|id| model.nodes.contains_key(id))
                .collect()
        };
        for id in &targets {
            let node = &model.nodes[id];
            let mut root_viewport = model.viewport;
            if context.bottom_safe_area > 0.
                && *id == model.root
                && node.kind != Kind::Navigation
                && !context.root_owns_bottom
            {
                root_viewport[1] = (root_viewport[1] - context.bottom_safe_area).max(0.);
            }
            let mut style = layout_style(node, *id == model.root, root_viewport);
            style.scrollbar_width = context.scrollbar_width;
            let navigation_viewport = context.navigation_viewport;
            if node.kind == Kind::Navigation && *id != model.root {
                style.size = Size {
                    width: Dimension::length(navigation_viewport[0]),
                    height: Dimension::length(navigation_viewport[1]),
                };
            }
            if node.kind == Kind::NavigationPage || page_content.contains_key(id) {
                if node.kind == Kind::NavigationPage {
                    style.position = Position::Absolute;
                }
                style.size = Size {
                    width: Dimension::length(navigation_viewport[0]),
                    height: Dimension::length(
                        (navigation_viewport[1]
                            - page_bottom_insets.get(id).copied().unwrap_or(0.)
                            - if page_content.get(id).copied().unwrap_or(
                                node.header.visible
                                    && !node.header.large_title
                                    && node.header.opacity == 1.,
                            ) {
                                context.bar_height
                            } else {
                                0.
                            })
                        .max(0.),
                    ),
                };
            }
            if node.kind == Kind::ModalHost {
                // Presented above the owner in its own native container: always
                // the full window viewport, independent of the owner's geometry.
                style.position = Position::Absolute;
                style.inset = taffy::Rect {
                    left: LengthPercentageAuto::length(0.),
                    top: LengthPercentageAuto::length(0.),
                    right: LengthPercentageAuto::auto(),
                    bottom: LengthPercentageAuto::auto(),
                };
                style.margin = taffy::Rect::zero();
                style.size = Size {
                    width: Dimension::length(model.viewport[0]),
                    height: Dimension::length(model.viewport[1]),
                };
            }
            if let Some(taffy_id) = ids.get(id).copied() {
                if tree.style(taffy_id)? != &style {
                    tree.set_style(taffy_id, style)?;
                }
                if baseline.nodes.get(id).is_some_and(|old| {
                    old.text != node.text
                        || old.font_revision != node.font_revision
                        || old.font_asset != node.font_asset
                        || old.font_axes != node.font_axes
                        || old.text_runs != node.text_runs
                        || old.typography != node.typography
                        || old.style != node.style
                        || old.control != node.control
                        || old.text_input != node.text_input
                        || old.image != node.image
                }) {
                    tree.mark_dirty(taffy_id)?;
                }
            } else {
                let taffy_id = if node.kind.is_container() {
                    tree.new_leaf(style)?
                } else {
                    tree.new_leaf_with_context(style, *id)?
                };
                ids.insert(*id, taffy_id);
            }
        }
        for id in &since_baseline {
            let Some(node) = model.nodes.get(id) else {
                continue;
            };
            if baseline
                .nodes
                .get(id)
                .is_none_or(|old| old.children != node.children)
            {
                let children: Vec<_> = node.children.iter().map(|id| ids[id]).collect();
                tree.set_children(ids[id], &children)?;
            }
        }
        if model.root != 0 {
            #[cfg(test)]
            {
                self.layout_passes += 1;
            }
            let mut failure = None;
            tree.compute_layout_with_measure(
                ids[&model.root],
                Size {
                    width: AvailableSpace::Definite(model.viewport[0]),
                    height: AvailableSpace::Definite(model.viewport[1]),
                },
                |known, available, _, context, _| {
                    // A native measurer may leave a pending JNI exception. Once
                    // it fails, do not make additional native calls in this batch.
                    if failure.is_some() {
                        return Size::ZERO;
                    }
                    let Some(id) = context else {
                        return Size::ZERO;
                    };
                    let node = &model.nodes[id];
                    // Text and button sizes depend only on the node and the query.
                    let pure = matches!(node.kind, Kind::Text | Kind::Button);
                    if pure {
                        if let Some(size) = self
                            .text_sizes
                            .get(id)
                            .filter(|entry| Arc::ptr_eq(&entry.node, node))
                            .and_then(|entry| {
                                entry.sizes.iter().find(|(q, _)| *q == (known, available))
                            })
                        {
                            return size.1;
                        }
                    }
                    match self.measure.measure(node, known, available) {
                        Ok(size)
                            if size.width.is_finite()
                                && size.height.is_finite()
                                && size.width >= 0.
                                && size.height >= 0. =>
                        {
                            if pure {
                                let entry =
                                    self.text_sizes.entry(*id).or_insert_with(|| TextSizes {
                                        node: node.clone(),
                                        sizes: Vec::new(),
                                    });
                                if !Arc::ptr_eq(&entry.node, node) || entry.sizes.len() >= 16 {
                                    entry.node = node.clone();
                                    entry.sizes.clear();
                                }
                                entry.sizes.push(((known, available), size));
                            }
                            size
                        }
                        Ok(size) => {
                            eprintln!("Invalid native measurement: node {id}, kind {:?}, known {known:?}, available {available:?}, result {size:?}", model.nodes[id].kind);
                            failure = Some(at(*id, Error::Measurement("invalid measured size")));
                            Size::ZERO
                        }
                        Err(error) => {
                            failure = Some(at(*id, error));
                            Size::ZERO
                        }
                    }
                },
            )?;
            if let Some(error) = failure {
                return Err(error);
            }
            let check_all = restyle_all || self.context.as_ref() != Some(&context);
            self.verify_finite(&model, &tree, &ids, &since_active, check_all)?;
        }
        // Deleted nodes release their sizes; rejected candidates may leave
        // entries for nodes that never committed, so the map is also bounded.
        for id in &since_active {
            if !model.nodes.contains_key(id) {
                self.text_sizes.remove(id);
            }
        }
        if self.text_sizes.len() > 2 * model.nodes.len() + 1024 {
            self.text_sizes.retain(|id, entry| {
                model
                    .nodes
                    .get(id)
                    .is_some_and(|node| Arc::ptr_eq(node, &entry.node))
            });
        }
        self.dirty_since_layout.clear();
        self.spare = Some(Generation {
            model: std::mem::replace(&mut self.model, model),
            tree: std::mem::replace(&mut self.tree, tree),
            ids: std::mem::replace(&mut self.ids, ids),
            context: self.context.replace(context),
            delta: since_active,
        });
        self.queue_actions(actions);
        crate::mark_committed();
        Ok(())
    }

    /// Rejects non-finite geometry. Subtrees with no changes since the active
    /// layout and an identical frame there were already verified and are skipped.
    fn verify_finite(
        &self,
        model: &Model,
        tree: &TaffyTree<u32>,
        ids: &HashMap<u32, NodeId>,
        since_active: &HashSet<u32>,
        check_all: bool,
    ) -> Result<()> {
        let finite = |id: u32| -> Result<&taffy::Layout> {
            let l = tree.layout(ids[&id])?;
            if [l.location.x, l.location.y, l.size.width, l.size.height]
                .iter()
                .all(|v| v.is_finite())
            {
                Ok(l)
            } else {
                Err(at(id, Error::Measurement("layout overflow")))
            }
        };
        if check_all {
            for id in ids.keys() {
                finite(*id)?;
            }
            return Ok(());
        }
        let mut changed_paths = HashSet::new();
        for id in since_active {
            let mut current = *id;
            while model.nodes.contains_key(&current) && changed_paths.insert(current) {
                match model.parents.get(&current) {
                    Some(parent) => current = *parent,
                    None => break,
                }
            }
        }
        // Child geometry is relative to the parent and depends only on the
        // parent's size and the (unchanged) subtree, so a moved but same-sized
        // unchanged node keeps the already verified subtree below it.
        let mut pending = vec![model.root];
        while let Some(id) = pending.pop() {
            let layout = finite(id)?;
            let unchanged = !changed_paths.contains(&id)
                && self
                    .ids
                    .get(&id)
                    .and_then(|active| self.tree.layout(*active).ok())
                    .is_some_and(|active| active.size == layout.size);
            if !unchanged {
                pending.extend(model.nodes[&id].children.iter().copied());
            }
        }
        Ok(())
    }
}
const UNKNOWN: Size<Option<f32>> = Size {
    width: None,
    height: None,
};
const MAX_CONTENT: Size<AvailableSpace> = Size {
    width: AvailableSpace::MaxContent,
    height: AvailableSpace::MaxContent,
};
fn layout_style(node: &Node, root: bool, viewport: [f32; 2]) -> taffy::Style {
    let a = &node.advanced_layout;
    let mut margin = node.extended_layout.margin;
    let mut insets = node.behavior.insets;
    let (start, end) = if node.resolved_flow == 2 {
        (2, 0)
    } else {
        (0, 2)
    };
    if let Some(v) = a.logical[0] {
        margin[start] = v;
    }
    if let Some(v) = a.logical[1] {
        margin[end] = v;
    }
    if let Some(v) = a.logical[4] {
        insets[start] = Some(v);
    }
    if let Some(v) = a.logical[5] {
        insets[end] = Some(v);
    }
    let tracks = |tracks: &[protocol::GridTrack]| {
        tracks
            .iter()
            .map(|t| match t.unit {
                1 => length(t.value),
                2 => percent(t.value / 100.),
                3 => fr(t.value),
                _ => auto(),
            })
            .collect()
    };
    let placement = |start: u16, count: u16| taffy::geometry::Line {
        start: if start == 0 {
            GridPlacement::Auto
        } else {
            line(start as i16)
        },
        end: span(count),
    };
    taffy::Style {
        direction: if node.resolved_flow == 2 {
            taffy::style::Direction::Rtl
        } else {
            taffy::style::Direction::Ltr
        },
        grid_template_columns: tracks(&a.columns),
        grid_template_rows: tracks(&a.rows),
        grid_column: placement(a.column, a.column_span),
        grid_row: placement(a.row, a.row_span),
        align_content: match a.align_content {
            1 => Some(AlignContent::START),
            2 => Some(AlignContent::CENTER),
            3 => Some(AlignContent::END),
            4 => Some(AlignContent::STRETCH),
            5 => Some(AlignContent::SPACE_BETWEEN),
            6 => Some(AlignContent::SPACE_AROUND),
            7 => Some(AlignContent::SPACE_EVENLY),
            _ => None,
        },
        display: if node.behavior.visibility == 2 {
            Display::None
        } else if a.grid {
            Display::Grid
        } else {
            Display::Flex
        },
        position: if node.behavior.position == 1 {
            Position::Absolute
        } else {
            Position::Relative
        },
        aspect_ratio: node.behavior.aspect_ratio,
        inset: Rect {
            left: insets[0]
                .map(LengthPercentageAuto::length)
                .unwrap_or(LengthPercentageAuto::auto()),
            top: insets[1]
                .map(LengthPercentageAuto::length)
                .unwrap_or(LengthPercentageAuto::auto()),
            right: insets[2]
                .map(LengthPercentageAuto::length)
                .unwrap_or(LengthPercentageAuto::auto()),
            bottom: insets[3]
                .map(LengthPercentageAuto::length)
                .unwrap_or(LengthPercentageAuto::auto()),
        },
        overflow: if node.kind == Kind::ScrollView {
            Point {
                x: if node.scroll_axis == 1 {
                    Overflow::Scroll
                } else {
                    Overflow::Hidden
                },
                y: if node.scroll_axis == 0 {
                    Overflow::Scroll
                } else {
                    Overflow::Hidden
                },
            }
        } else {
            Point {
                x: Overflow::Visible,
                y: Overflow::Visible,
            }
        },
        flex_direction: if (if node.kind == Kind::ScrollView {
            node.scroll_axis
        } else {
            node.layout.direction
        }) == 0
        {
            if a.reverse {
                FlexDirection::ColumnReverse
            } else {
                FlexDirection::Column
            }
        } else {
            if a.reverse {
                FlexDirection::RowReverse
            } else {
                FlexDirection::Row
            }
        },
        flex_grow: node.layout.grow,
        gap: Size {
            width: LengthPercentage::length(a.column_gap.unwrap_or(node.layout.gap)),
            height: LengthPercentage::length(a.row_gap.unwrap_or(node.layout.gap)),
        },
        justify_content: Some(match node.layout.main_alignment {
            1 => JustifyContent::CENTER,
            2 => JustifyContent::END,
            3 => JustifyContent::SPACE_BETWEEN,
            4 => JustifyContent::SPACE_AROUND,
            5 => JustifyContent::SPACE_EVENLY,
            _ => JustifyContent::START,
        }),
        align_items: Some(match node.layout.cross_alignment {
            1 => AlignItems::START,
            2 => AlignItems::CENTER,
            3 => AlignItems::END,
            _ => AlignItems::STRETCH,
        }),
        flex_shrink: node.layout.shrink,
        min_size: Size {
            width: node
                .extended_layout
                .min_width
                .map(Dimension::length)
                .unwrap_or(if node.layout.shrink > 0. {
                    Dimension::length(0.)
                } else {
                    Dimension::auto()
                }),
            height: node
                .extended_layout
                .min_height
                .map(Dimension::length)
                .unwrap_or(if node.layout.shrink > 0. {
                    Dimension::length(0.)
                } else {
                    Dimension::auto()
                }),
        },
        max_size: Size {
            width: node
                .extended_layout
                .max_width
                .map(Dimension::length)
                .unwrap_or(Dimension::auto()),
            height: node
                .extended_layout
                .max_height
                .map(Dimension::length)
                .unwrap_or(Dimension::auto()),
        },
        margin: Rect {
            left: LengthPercentageAuto::length(margin[0]),
            top: LengthPercentageAuto::length(margin[1]),
            right: LengthPercentageAuto::length(margin[2]),
            bottom: LengthPercentageAuto::length(margin[3]),
        },
        flex_basis: node
            .extended_layout
            .basis
            .map(Dimension::length)
            .unwrap_or(Dimension::auto()),
        flex_wrap: match node.extended_layout.wrap {
            1 => FlexWrap::Wrap,
            2 => FlexWrap::WrapReverse,
            _ => FlexWrap::NoWrap,
        },
        align_self: match node.extended_layout.align_self {
            1 => Some(AlignSelf::STRETCH),
            2 => Some(AlignSelf::START),
            3 => Some(AlignSelf::CENTER),
            4 => Some(AlignSelf::END),
            _ => None,
        },
        padding: Rect {
            left: LengthPercentage::length(node.padding()[0]),
            top: LengthPercentage::length(node.padding()[1]),
            right: LengthPercentage::length(node.padding()[2]),
            bottom: LengthPercentage::length(node.padding()[3]),
        },
        size: if root {
            Size {
                width: Dimension::length(viewport[0]),
                height: Dimension::length(viewport[1]),
            }
        } else {
            Size {
                width: node
                    .behavior
                    .width_percent
                    .map(|v| Dimension::percent(v / 100.))
                    .or_else(|| node.layout.width.map(Dimension::length))
                    .unwrap_or(Dimension::auto()),
                height: node
                    .behavior
                    .height_percent
                    .map(|v| Dimension::percent(v / 100.))
                    .or_else(|| node.layout.height.map(Dimension::length))
                    .unwrap_or(Dimension::auto()),
            }
        },
        ..Default::default()
    }
}

#[cfg(test)]
mod incremental_tests;
#[cfg(test)]
mod perf;
