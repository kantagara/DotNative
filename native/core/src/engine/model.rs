use super::{Node, MAX_DEPTH, MAX_NODES};
use crate::{
    protocol::{self, Command, Kind, Style as UiStyle},
    Error, Result,
};
use std::{collections::HashSet, sync::Arc};

/// What one `Model::apply` changed. Consumers use it to keep the common case
/// (a few changed nodes) proportional to the change instead of the tree size.
#[derive(Clone, Default)]
pub(crate) struct Changes {
    /// Every node created, mutated or removed by the batch. Nodes outside this
    /// set still share their `Arc` with the previous model.
    pub(crate) ids: HashSet<u32>,
    /// Validate and resolve the whole tree (root changed or ambiguous parents).
    pub(super) full: bool,
    /// A node was listed by two parents at some point; the parent index is rebuilt.
    pub(super) ambiguous: bool,
    pub(super) new_edges: Vec<(u32, u32)>,
    pub(super) detached: Vec<u32>,
    pub(super) created: Vec<u32>,
    pub(super) paint: HashSet<u32>,
    pub(super) z_changed: Vec<u32>,
    pub(super) flow: Vec<u32>,
}

#[derive(Clone, Default)]
pub(super) struct Model {
    pub(super) nodes: im::HashMap<u32, Arc<Node>>,
    pub(super) root: u32,
    pub(super) last_id: u32,
    pub(super) viewport: [f32; 2],
    pub(super) font_revision: u64,
    /// Last assigned `Node::revision`.
    pub(super) revision: u64,
    pub(super) font_assets: im::HashMap<u32, crate::font_assets::FontAsset>,
    /// Child -> parent index. Exact whenever the model is committed.
    pub(super) parents: im::HashMap<u32, u32>,
    /// Navigation, pages, bottom bars and desktop shells (validated every batch).
    pub(super) special: im::OrdSet<u32>,
    /// Nodes with a layout observer revision.
    pub(super) observers: im::OrdSet<u32>,
    pub(super) changes: Changes,
    /// Application base flow inherited by the root: 1 LTR, 2 RTL.
    pub(super) base_flow: u8,
}

/// Records the node an error refers to for crash diagnostics.
pub(super) fn at(id: u32, error: Error) -> Error {
    crate::diagnostics::node(id);
    error
}

pub(super) fn is_special(kind: Kind) -> bool {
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
    pub(super) fn hosts_window_navigation(&self, id: u32) -> bool {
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

    pub(super) fn apply(&mut self, commands: &[Command<'_>]) -> Result<Changes> {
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
    pub(super) fn relink(&mut self, parent: u32, old: &[u32], new: &[u32]) {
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
    pub(super) fn attached(&self, id: u32, live: &mut Option<HashSet<u32>>) -> Result<bool> {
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

    pub(super) fn finish_deletes(&mut self, deleted: &HashSet<u32>) {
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

    pub(super) fn node_mut(&mut self, id: u32) -> Result<&mut Node> {
        let node = self
            .nodes
            .get_mut(&id)
            .ok_or_else(|| at(id, Error::Tree("unknown node ID")))?;
        self.changes.ids.insert(id);
        Ok(Arc::make_mut(node))
    }

    pub(super) fn reachable(&self) -> Result<HashSet<u32>> {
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
    pub(super) fn resolve_all(&mut self) -> Result<()> {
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
    pub(super) fn paint_order(&self, id: u32) -> Result<Option<Vec<u32>>> {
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
    pub(super) fn depth(&self, id: u32) -> Result<usize> {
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
    pub(super) fn resolve_changed(&mut self) -> Result<()> {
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
