//! Id sets for incremental presentation. A full delta visits every node exactly
//! as before; otherwise each sync phase visits only the ids derived here from
//! the engine's `PresentDelta` (a node outside created/changed is the very
//! `Arc<Node>` applied last time, and outside created/moved has the same frame).
use super::*;
use crate::PresentDelta;
use std::sync::Arc;

/// The ids each sync phase loops over.
pub(super) struct Visit {
    /// Created or changed nodes: create, configure, children, gestures and
    /// every other phase whose inputs are fields of the node itself.
    pub configure: Vec<u32>,
    /// Created, changed or moved nodes: frames and layers.
    pub touched: Vec<u32>,
}

impl Visit {
    pub(super) fn new(engine: &Engine, delta: &PresentDelta) -> Self {
        if delta.full {
            let all: Vec<u32> = engine.nodes().map(|(id, _)| id).collect();
            return Self {
                touched: all.clone(),
                configure: all,
            };
        }
        Self {
            configure: delta
                .created
                .iter()
                .chain(delta.changed.iter())
                .copied()
                .collect(),
            touched: delta.touched().collect(),
        }
    }

    /// Navigation nodes to sync: a full delta takes every one; otherwise those
    /// touched, those with a touched page (child) and those in `busy`. A
    /// navigation reads its own node, its pages and its own frame.
    pub(super) fn navigations(
        &self,
        engine: &Engine,
        full: bool,
        busy: &HashSet<u32>,
    ) -> HashSet<u32> {
        let is_navigation = |id: u32| engine.node(id).is_some_and(|n| n.kind == Kind::Navigation);
        if full {
            return engine
                .nodes()
                .filter(|(_, n)| n.kind == Kind::Navigation)
                .map(|(id, _)| id)
                .collect();
        }
        let mut ids: HashSet<u32> = busy.clone();
        for id in &self.touched {
            if is_navigation(*id) {
                ids.insert(*id);
            }
            if let Some(parent) = engine.parent(*id).filter(|p| is_navigation(*p)) {
                ids.insert(parent);
            }
        }
        ids
    }

    /// Scroll views and virtual lists whose content must be reconfigured: the
    /// node itself was touched, or a node their content size or cell layout is
    /// derived from was (a scroll view's children frames; a virtual list's
    /// document and rows). A removed child makes its parent `changed`.
    /// A page's root scroll view also follows its navigation (the bar changes
    /// its adjusted content inset without touching the scroll node), so the
    /// root children of `navigations`' pages are included.
    pub(super) fn content_ids(
        &self,
        engine: &Engine,
        full: bool,
        navigations: &HashSet<u32>,
    ) -> Vec<u32> {
        let is_content = |node: &Node| node.virtual_list || node.kind == Kind::ScrollView;
        if full {
            return engine
                .nodes()
                .filter(|(_, node)| is_content(node))
                .map(|(id, _)| id)
                .collect();
        }
        let mut ids = HashSet::new();
        for page in navigations
            .iter()
            .filter_map(|id| engine.node(*id))
            .flat_map(|navigation| navigation.children.iter())
        {
            let root = engine
                .node(*page)
                .and_then(|page| page.children.first())
                .copied();
            if let Some((root, node)) = root.and_then(|id| Some((id, engine.node(id)?))) {
                if is_content(node) {
                    ids.insert(root);
                }
            }
        }
        for id in &self.touched {
            let Some(node) = engine.node(*id) else {
                continue;
            };
            if is_content(node) {
                ids.insert(*id);
            }
            let Some(parent) = engine.parent(*id) else {
                continue;
            };
            if engine.node(parent).is_some_and(is_content) {
                ids.insert(parent);
            }
            // Rows hang under the list's document: list -> document -> row.
            if let Some(list) = engine.parent(parent) {
                if engine
                    .node(list)
                    .is_some_and(|n| n.virtual_list && n.children.first() == Some(&parent))
                {
                    ids.insert(list);
                }
            }
        }
        ids.into_iter().collect()
    }
}

/// True for a virtual list and for its document (its only child): their child
/// views are owned by the collection view, not attached by the children phase.
pub(super) fn is_virtual_parent(engine: &Engine, id: u32) -> bool {
    let Some(node) = engine.node(id) else {
        return false;
    };
    node.virtual_list
        || engine
            .parent(id)
            .and_then(|parent| engine.node(parent))
            .is_some_and(|parent| parent.virtual_list && parent.children.first() == Some(&id))
}

/// Transfer complete compatible row trees between logical items in one commit
/// (see `platform::row_recycling::plan`, of which this is the delta-aware
/// copy). Only lists whose node or document changed can have rows to
/// transfer: rows are children of the document, so a removed or created row
/// changes it.
pub(super) fn recycle_plan(
    previous: &imbl::HashMap<u32, Arc<Node>>,
    engine: &Engine,
    delta: &PresentDelta,
) -> Vec<(u32, u32)> {
    if delta.full {
        return crate::platform::row_recycling::plan(previous, engine);
    }
    let mut lists = HashSet::new();
    for id in delta.created.iter().chain(delta.changed.iter()) {
        let Some(node) = engine.node(*id) else {
            continue;
        };
        if node.virtual_list {
            lists.insert(*id);
        } else if let Some(parent) = engine.parent(*id) {
            if engine
                .node(parent)
                .is_some_and(|p| p.virtual_list && p.children.first() == Some(id))
            {
                lists.insert(parent);
            }
        }
    }
    fn tree<'a>(
        id: u32,
        get: &impl Fn(u32) -> Option<&'a Node>,
        absent: &impl Fn(u32) -> bool,
        ids: &mut Vec<u32>,
        shape: &mut Vec<(u8, usize)>,
    ) -> bool {
        let Some(node) = get(id) else { return false };
        if ids.len() >= 256
            || !absent(id)
            || !matches!(node.kind, Kind::VStack | Kind::Text | Kind::Button)
            || !node.background_image.is_empty()
            || crate::events::is_interacting(id)
        {
            return false;
        }
        ids.push(id);
        shape.push((node.kind as u8, node.children.len()));
        node.children
            .iter()
            .all(|child| tree(*child, get, absent, ids, shape))
    }
    let mut result = Vec::new();
    for list_id in lists {
        let Some(list) = engine.node(list_id) else {
            continue;
        };
        let Some(old_list) = previous.get(&list_id) else {
            continue;
        };
        let Some(old_document) = old_list.children.first().and_then(|id| previous.get(id)) else {
            continue;
        };
        let Some(document) = list.children.first().and_then(|id| engine.node(*id)) else {
            continue;
        };
        let mut spare: HashMap<Vec<(u8, usize)>, Vec<Vec<u32>>> = HashMap::new();
        for row in &old_document.children {
            let (mut ids, mut shape) = (Vec::new(), Vec::new());
            if tree(
                *row,
                &|id| previous.get(&id).map(AsRef::as_ref),
                &|id| engine.node(id).is_none(),
                &mut ids,
                &mut shape,
            ) {
                spare.entry(shape).or_default().push(ids);
            }
        }
        for row in &document.children {
            let (mut ids, mut shape) = (Vec::new(), Vec::new());
            if tree(
                *row,
                &|id| engine.node(id),
                &|id| !previous.contains_key(&id),
                &mut ids,
                &mut shape,
            ) {
                if let Some(old) = spare.get_mut(&shape).and_then(Vec::pop) {
                    result.extend(old.into_iter().zip(ids));
                }
            }
        }
    }
    result
}
