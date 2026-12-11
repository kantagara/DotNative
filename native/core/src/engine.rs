use crate::{
    protocol::{self, Command, Kind},
    Error, Result,
};
use std::{
    collections::{HashMap, HashSet},
    sync::Arc,
};
use taffy::prelude::*;

const MAX_NODES: usize = 100_000;
const MAX_DEPTH: usize = 256;
mod node;
pub use node::Node;
mod style;
use style::layout_style;
mod measure;
pub use measure::{Frame, Measure, RequireNativeMeasure};
mod apply;
mod model;
mod tree;
use model::{at, Model};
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
#[cfg(test)]
mod incremental_tests;
#[cfg(test)]
mod perf;
