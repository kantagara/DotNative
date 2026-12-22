use super::Node;
use crate::{protocol::Kind, Error, Result};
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
    pub(super) nodes: imbl::HashMap<u32, Arc<Node>>,
    pub(super) root: u32,
    pub(super) last_id: u32,
    pub(super) viewport: [f32; 2],
    pub(super) font_revision: u64,
    /// Last assigned `Node::revision`.
    pub(super) revision: u64,
    pub(super) font_assets: imbl::HashMap<u32, crate::font_assets::FontAsset>,
    /// Child -> parent index. Exact whenever the model is committed.
    pub(super) parents: imbl::HashMap<u32, u32>,
    /// Navigation, pages, bottom bars and desktop shells (validated every batch).
    pub(super) special: imbl::OrdSet<u32>,
    /// Nodes with a layout observer revision.
    pub(super) observers: imbl::OrdSet<u32>,
    /// Wrapping columns with a maximum height (see `wrap`).
    pub(super) limited_columns: imbl::OrdSet<u32>,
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
    /// The desktop shell that owns the window's navigation host: the root itself,
    /// or the first child of a window wrapper (OverlayHost wraps the app in a VStack).
    pub(super) fn desktop_shell(&self) -> Option<&Node> {
        let root = self.nodes.get(&self.root)?;
        if root.kind == Kind::DesktopNavigation {
            return Some(root);
        }
        root.children
            .first()
            .and_then(|id| self.nodes.get(id))
            .filter(|node| node.kind == Kind::DesktopNavigation)
            .map(|node| &**node)
    }

    /// Navigation may be the window root, the first child of a window shell
    /// (OverlayHost wraps the app in a VStack), or the sole child of a desktop shell.
    pub(super) fn hosts_window_navigation(&self, id: u32) -> bool {
        if id == self.root {
            return true;
        }
        let Some(root) = self.nodes.get(&self.root) else {
            return false;
        };
        if root.kind != Kind::DesktopNavigation && root.children.first() == Some(&id) {
            return true;
        }
        self.desktop_shell()
            .is_some_and(|shell| shell.children.as_slice() == [id])
    }

    pub(super) fn node_mut(&mut self, id: u32) -> Result<&mut Node> {
        let node = self
            .nodes
            .get_mut(&id)
            .ok_or_else(|| at(id, Error::Tree("unknown node ID")))?;
        self.changes.ids.insert(id);
        Ok(Arc::make_mut(node))
    }
}
