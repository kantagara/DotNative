use crate::ids::{IdMap, IdSet};
use crate::{
    protocol::{self, Command, Kind},
    Error, Result,
};
use std::sync::Arc;
use taffy::prelude::*;

const MAX_NODES: usize = 100_000;
const MAX_DEPTH: usize = 256;
mod node;
pub use node::Node;
mod measure;
mod measure_cache;
mod style;
mod wrap;
pub use measure::{Frame, Measure, RequireNativeMeasure};
mod apply;
pub(crate) mod blobs;
mod build;
mod commit;
mod delta;
pub use delta::PresentDelta;
mod layout;
mod layout_tree;
mod validate;
use layout::LayoutContext;
use layout_tree::LayoutTree;
mod model;
#[cfg_attr(not(target_os = "android"), allow(dead_code))]
mod scene;
mod tree;
use model::{at, Model};
pub(crate) use scene::NodeTree;
#[cfg(target_os = "android")]
pub(crate) use scene::{Scene, SceneUpdate};
/// One committed layout generation.
struct Generation {
    model: Model,
    tree: LayoutTree,
    ids: IdMap<NodeId>,
    context: Option<LayoutContext>,
    /// Nodes changed between this generation and the active one.
    delta: IdSet,
}

pub struct Engine {
    model: Model,
    tree: LayoutTree,
    ids: IdMap<NodeId>,
    context: Option<LayoutContext>,
    measure: Box<dyn Measure>,
    spare: Option<Generation>,
    /// Nodes changed by presentation-only commits since the active layout.
    dirty_since_layout: IdSet,
    reported_layouts: IdMap<(u32, f32, f32)>,
    /// What changed since the last `take_present_delta`.
    present: delta::PresentState,
    /// Committed imperative requests (dialogs, scripts) awaiting presentation.
    actions: Vec<crate::native_controls::Action>,
    /// Native sizes of text-bearing leaves by measured content. Both layout
    /// generations, and every node that repeats a content, ask the platform once.
    measured: measure_cache::MeasureCache,
    #[cfg(test)]
    pub(crate) layout_passes: usize,
    /// Tests: take the present delta whenever it is full so every later commit
    /// is cross-checked against a full diff (`check_pending`).
    #[cfg(test)]
    pub(crate) auto_present: bool,
}
impl Engine {
    pub fn new(measure: Box<dyn Measure>) -> Self {
        Self {
            model: Model::default(),
            tree: LayoutTree::default(),
            ids: IdMap::default(),
            context: None,
            measured: measure_cache::MeasureCache::new(measure.adaptive_measure_cache()),
            measure,
            spare: None,
            dirty_since_layout: IdSet::default(),
            reported_layouts: IdMap::default(),
            present: delta::PresentState::new(),
            actions: Vec::new(),
            #[cfg(test)]
            layout_passes: 0,
            #[cfg(test)]
            auto_present: false,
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
    #[cfg(any(test, not(target_os = "android")))]
    pub(crate) fn presentation_nodes(&self) -> crate::ids::SharedIdMap<Arc<Node>> {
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
        let mut current = IdMap::default();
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
        let layout = self.tree.layout(*id);
        Ok(Frame {
            x: layout.location.x,
            y: layout.location.y,
            width: layout.size.width,
            height: layout.size.height,
        })
    }
    /// Parses borrowed bytes, validates a candidate, and commits only a fully
    /// laid-out tree. Old state survives errors. The native measurer must not
    /// perform presentation mutations; those belong after successful commit.
    pub fn flush(&mut self, bytes: &[u8]) -> Result<()> {
        let commands = Self::parse(bytes)?;
        self.commit_parsed(&commands)
    }
    /// Resets diagnostics and parses a batch. First half of `flush`.
    pub(crate) fn parse(bytes: &[u8]) -> Result<Vec<Command<'_>>> {
        crate::diagnostics::reset();
        protocol::parse(bytes)
    }
    /// Commits an already parsed batch and queues accessibility requests.
    /// Second half of `flush`.
    pub(crate) fn commit_parsed(&mut self, commands: &[Command<'_>]) -> Result<()> {
        self.commit(commands)?;
        crate::accessibility::queue_requests(commands);
        Ok(())
    }
}
#[cfg(test)]
mod incremental_tests;
#[cfg(test)]
mod test_tree;
