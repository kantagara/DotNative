//! The committed tree as a value of its own.
//!
//! An adapter that presents on another thread than the one that lays out cannot read the engine.
//! It gets a [`Scene`]: the nodes, parents and frames of one commit. Taking one is cheap, because
//! consecutive scenes share everything that did not change.

use super::{Engine, Frame, Node, PresentDelta};
use crate::ids::SharedIdMap;
use crate::{accessibility::Request, native_controls::Action, Error, Result};
use std::sync::Arc;

/// What presenting reads from a committed tree, whichever form it has.
pub(crate) trait NodeTree {
    fn node(&self, id: u32) -> Option<&Node>;
    /// Every live node; the order is unspecified.
    fn nodes(&self) -> impl Iterator<Item = (u32, &Node)>;
    /// Parent of an attached node; `None` for the root and unknown ids.
    fn parent(&self, id: u32) -> Option<u32>;
}

impl NodeTree for Engine {
    fn node(&self, id: u32) -> Option<&Node> {
        Engine::node(self, id)
    }
    fn nodes(&self) -> impl Iterator<Item = (u32, &Node)> {
        Engine::nodes(self)
    }
    fn parent(&self, id: u32) -> Option<u32> {
        Engine::parent(self, id)
    }
}

/// An immutable copy of one committed tree.
#[derive(Clone, Default)]
pub(crate) struct Scene {
    nodes: SharedIdMap<Arc<Node>>,
    parents: SharedIdMap<u32>,
    frames: SharedIdMap<Frame>,
    root: u32,
    window_background: [u8; 4],
}

impl NodeTree for Scene {
    fn node(&self, id: u32) -> Option<&Node> {
        self.nodes.get(&id).map(Arc::as_ref)
    }
    fn nodes(&self) -> impl Iterator<Item = (u32, &Node)> {
        self.nodes.iter().map(|(id, node)| (*id, node.as_ref()))
    }
    fn parent(&self, id: u32) -> Option<u32> {
        self.parents.get(&id).copied()
    }
}

impl Scene {
    pub(crate) fn root(&self) -> u32 {
        self.root
    }
    pub(crate) fn window_background(&self) -> [u8; 4] {
        self.window_background
    }
    pub(crate) fn node_count(&self) -> usize {
        self.nodes.len()
    }
    pub(crate) fn presentation_nodes(&self) -> SharedIdMap<Arc<Node>> {
        self.nodes.clone()
    }
    pub(crate) fn frame(&self, id: u32) -> Result<Frame> {
        self.frames
            .get(&id)
            .copied()
            .ok_or(Error::Tree("unknown frame ID"))
    }
}

/// Everything one present needs: the tree, what changed since the previous present, and requests.
#[derive(Default)]
pub(crate) struct SceneUpdate {
    pub scene: Scene,
    pub delta: PresentDelta,
    pub actions: Vec<Action>,
    pub requests: Vec<Request>,
}

impl SceneUpdate {
    /// Adds a later update to one that was not presented yet.
    pub(crate) fn merge(&mut self, later: SceneUpdate) {
        self.scene = later.scene;
        self.delta.merge(later.delta);
        self.actions.extend(later.actions);
        self.requests.extend(later.requests);
    }
}

impl Engine {
    /// The update since the previous call. `previous` is the scene of that call.
    pub(crate) fn take_scene_update(&mut self, previous: &Scene) -> Result<SceneUpdate> {
        let delta = self.take_present_delta();
        let frames = self.scene_frames(previous, &delta).inspect_err(|_| {
            self.invalidate_presentation();
        })?;
        Ok(SceneUpdate {
            scene: Scene {
                nodes: self.model.nodes.clone(),
                parents: self.model.parents.clone(),
                frames,
                root: self.root(),
                window_background: self.window_background(),
            },
            delta,
            actions: self.take_actions(),
            requests: crate::accessibility::take_requests(),
        })
    }

    fn scene_frames(&self, previous: &Scene, delta: &PresentDelta) -> Result<SharedIdMap<Frame>> {
        if delta.full {
            return self
                .model
                .nodes
                .keys()
                .map(|id| Ok((*id, self.frame(*id)?)))
                .collect();
        }
        let mut frames = previous.frames.clone();
        for id in &delta.removed {
            frames.remove(id);
        }
        for id in delta.created.iter().chain(&delta.moved) {
            frames.insert(*id, self.frame(*id)?);
        }
        Ok(frames)
    }
}

#[cfg(test)]
mod tests;
