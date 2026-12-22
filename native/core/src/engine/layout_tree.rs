//! The tree Taffy lays out: styles, cached results and geometry of every node.
//!
//! This is Taffy's low-level tree interface instead of its `TaffyTree`. Layout
//! recurses once per tree level, and DotNative accepts trees 256 levels deep on
//! main threads with 1 MB of stack. `TaffyTree` compiles grid layout, leaf layout
//! and absolute positioning into the recursive function, so that every level pays
//! for all of them. Here they stay outside of it.
//!
//! Coordinates are logical and never rounded: pixel snapping belongs to the native
//! display scale.

use taffy::{
    compute_cached_layout, compute_flexbox_layout, compute_grid_layout, compute_hidden_layout,
    compute_oof_layout, compute_root_layout, prelude::*, Cache, CacheTree, ClearState,
    DetailedGridInfo, DetailedLayoutInfo, Layout, LayoutContainingBlock, LayoutFlexboxContainer,
    LayoutGridContainer, LayoutInput, LayoutOutput, LayoutPartialTree, RunMode,
    TraversePartialTree, TraverseTree,
};

#[derive(Clone)]
struct LayoutNode {
    style: Style,
    /// The model node measured by a leaf; `None` for containers.
    measured: Option<u32>,
    parent: Option<NodeId>,
    children: Vec<NodeId>,
    layout: Layout,
    cache: Cache,
    /// Tracks of a grid, which place its absolutely positioned children.
    grid: DetailedLayoutInfo,
}

impl LayoutNode {
    fn new(style: Style, measured: Option<u32>) -> Self {
        Self {
            style,
            measured,
            parent: None,
            children: vec![],
            layout: Layout::new(),
            cache: Cache::new(),
            grid: DetailedLayoutInfo::None,
        }
    }
}

/// Node ids are indexes. A removed id is used again for a later node.
#[derive(Clone, Default)]
pub(super) struct LayoutTree {
    nodes: Vec<LayoutNode>,
    free: Vec<NodeId>,
}

impl LayoutTree {
    fn node(&self, id: NodeId) -> &LayoutNode {
        &self.nodes[usize::from(id)]
    }

    fn node_mut(&mut self, id: NodeId) -> &mut LayoutNode {
        &mut self.nodes[usize::from(id)]
    }

    /// Adds a container, or a leaf that is measured as the model node `measured`.
    pub(super) fn insert(&mut self, style: Style, measured: Option<u32>) -> NodeId {
        let node = LayoutNode::new(style, measured);
        if let Some(id) = self.free.pop() {
            *self.node_mut(id) = node;
            return id;
        }
        self.nodes.push(node);
        NodeId::from(self.nodes.len() - 1)
    }

    pub(super) fn remove(&mut self, id: NodeId) {
        let removed = std::mem::replace(self.node_mut(id), LayoutNode::new(Style::DEFAULT, None));
        if let Some(parent) = removed.parent {
            self.node_mut(parent).children.retain(|child| *child != id);
            self.mark_dirty(parent);
        }
        for child in removed.children {
            self.node_mut(child).parent = None;
        }
        self.free.push(id);
    }

    pub(super) fn style(&self, id: NodeId) -> &Style {
        &self.node(id).style
    }

    pub(super) fn set_style(&mut self, id: NodeId, style: Style) {
        self.node_mut(id).style = style;
        self.mark_dirty(id);
    }

    pub(super) fn child(&self, parent: NodeId, index: usize) -> NodeId {
        self.node(parent).children[index]
    }

    pub(super) fn set_children(&mut self, parent: NodeId, children: &[NodeId]) {
        for child in std::mem::take(&mut self.node_mut(parent).children) {
            self.node_mut(child).parent = None;
        }
        for child in children {
            if let Some(previous) = self.node_mut(*child).parent.replace(parent) {
                self.node_mut(previous).children.retain(|id| id != child);
                self.mark_dirty(previous);
            }
        }
        self.node_mut(parent).children = children.to_vec();
        self.mark_dirty(parent);
    }

    /// Drops the cached results of a node and of its ancestors.
    pub(super) fn mark_dirty(&mut self, id: NodeId) {
        let mut current = Some(id);
        while let Some(id) = current {
            let node = self.node_mut(id);
            current = match node.cache.clear() {
                ClearState::Cleared => node.parent,
                // The ancestors of a node without results have none either.
                ClearState::AlreadyEmpty => None,
            };
        }
    }

    /// Geometry relative to the parent.
    pub(super) fn layout(&self, id: NodeId) -> &Layout {
        &self.node(id).layout
    }

    /// Lays out the tree below `root`. `leaf` lays out a node without children.
    pub(super) fn compute(
        &mut self,
        root: NodeId,
        viewport: [f32; 2],
        leaf: impl FnMut(LayoutInput, Option<u32>, &Style) -> LayoutOutput,
    ) {
        let space = Size {
            width: AvailableSpace::Definite(viewport[0]),
            height: AvailableSpace::Definite(viewport[1]),
        };
        compute_root_layout(&mut Pass { tree: self, leaf }, root, space);
    }
}

/// One layout of a tree.
struct Pass<'t, F> {
    tree: &'t mut LayoutTree,
    leaf: F,
}

impl<F> Pass<'_, F>
where
    F: FnMut(LayoutInput, Option<u32>, &Style) -> LayoutOutput,
{
    // The functions below are not inlined: see the module documentation.

    #[inline(never)]
    fn flexbox(&mut self, id: NodeId, input: LayoutInput) -> LayoutOutput {
        compute_flexbox_layout(self, id, input)
    }

    #[inline(never)]
    fn grid(&mut self, id: NodeId, input: LayoutInput) -> LayoutOutput {
        compute_grid_layout(self, id, input)
    }

    #[inline(never)]
    fn leaf(&mut self, id: NodeId, input: LayoutInput) -> LayoutOutput {
        let node = self.tree.node(id);
        (self.leaf)(input, node.measured, &node.style)
    }

    #[inline(never)]
    fn hide(&mut self, id: NodeId) -> LayoutOutput {
        compute_hidden_layout(self, id)
    }

    /// Positions the absolute boxes whose containing block is this node.
    #[inline(never)]
    fn absolute(&mut self, id: NodeId, output: &mut LayoutOutput) {
        compute_oof_layout(self, id, output);
    }
}

impl<F> LayoutPartialTree for Pass<'_, F>
where
    F: FnMut(LayoutInput, Option<u32>, &Style) -> LayoutOutput,
{
    type CoreContainerStyle<'a>
        = &'a Style
    where
        Self: 'a;
    type CustomIdent = <Style as taffy::CoreStyle>::CustomIdent;

    fn get_core_container_style(&self, id: NodeId) -> &Style {
        self.tree.style(id)
    }

    fn set_unrounded_layout(&mut self, id: NodeId, layout: &Layout) {
        self.tree.node_mut(id).layout = *layout;
    }

    /// No DotNative style produces a `calc()` value.
    fn resolve_calc_value(&self, _: taffy::CalcHandle, _: f32) -> f32 {
        0.
    }

    fn compute_child_layout(&mut self, id: NodeId, input: LayoutInput) -> LayoutOutput {
        if input.run_mode == RunMode::PerformHiddenLayout {
            return self.hide(id);
        }
        compute_cached_layout(self, id, input, |pass, id, input| {
            let node = pass.tree.node(id);
            let mut output = match (node.style.display, node.children.is_empty()) {
                (Display::None, _) => pass.hide(id),
                (_, true) => pass.leaf(id, input),
                (Display::Flex, false) => pass.flexbox(id, input),
                (Display::Grid, false) => pass.grid(id, input),
            };
            // Measuring must not write layouts: the final layout may come from the cache.
            if input.run_mode == RunMode::PerformLayout {
                pass.absolute(id, &mut output);
            }
            output
        })
    }
}

impl<F> CacheTree for Pass<'_, F> {
    fn cache_get(&self, id: NodeId, input: &LayoutInput) -> Option<LayoutOutput> {
        self.tree.node(id).cache.get(input)
    }

    fn cache_store(&mut self, id: NodeId, input: &LayoutInput, output: LayoutOutput) {
        self.tree.node_mut(id).cache.store(input, output);
    }

    fn cache_clear(&mut self, id: NodeId) {
        self.tree.node_mut(id).cache.clear();
    }
}

impl<F> TraversePartialTree for Pass<'_, F> {
    type ChildIter<'a>
        = std::iter::Copied<std::slice::Iter<'a, NodeId>>
    where
        Self: 'a;

    fn child_ids(&self, id: NodeId) -> Self::ChildIter<'_> {
        self.tree.node(id).children.iter().copied()
    }

    fn child_count(&self, id: NodeId) -> usize {
        self.tree.node(id).children.len()
    }

    fn get_child_id(&self, id: NodeId, index: usize) -> NodeId {
        self.tree.child(id, index)
    }
}

impl<F> TraverseTree for Pass<'_, F> {}

impl<F> LayoutContainingBlock for Pass<'_, F>
where
    F: FnMut(LayoutInput, Option<u32>, &Style) -> LayoutOutput,
{
    type OofItemStyle<'a>
        = &'a Style
    where
        Self: 'a;

    fn get_oof_item_style(&self, id: NodeId) -> &Style {
        self.tree.style(id)
    }

    // Taffy's list of absolute boxes per containing block is only read by its own
    // rounding pass. DotNative makes every parent the containing block.
    fn clear_hoisted_children(&mut self, _: NodeId) {}

    fn add_hoisted_children(&mut self, _: NodeId, _: &[NodeId]) {}

    fn get_detailed_layout_info(&self, id: NodeId) -> &DetailedLayoutInfo {
        &self.tree.node(id).grid
    }
}

impl<F> LayoutFlexboxContainer for Pass<'_, F>
where
    F: FnMut(LayoutInput, Option<u32>, &Style) -> LayoutOutput,
{
    type FlexboxContainerStyle<'a>
        = &'a Style
    where
        Self: 'a;
    type FlexboxItemStyle<'a>
        = &'a Style
    where
        Self: 'a;

    fn get_flexbox_container_style(&self, id: NodeId) -> &Style {
        self.tree.style(id)
    }

    fn get_flexbox_child_style(&self, id: NodeId) -> &Style {
        self.tree.style(id)
    }
}

impl<F> LayoutGridContainer for Pass<'_, F>
where
    F: FnMut(LayoutInput, Option<u32>, &Style) -> LayoutOutput,
{
    type GridContainerStyle<'a>
        = &'a Style
    where
        Self: 'a;
    type GridItemStyle<'a>
        = &'a Style
    where
        Self: 'a;

    fn get_grid_container_style(&self, id: NodeId) -> &Style {
        self.tree.style(id)
    }

    fn get_grid_child_style(&self, id: NodeId) -> &Style {
        self.tree.style(id)
    }

    fn set_detailed_grid_info(&mut self, id: NodeId, info: DetailedGridInfo) {
        self.tree.node_mut(id).grid = DetailedLayoutInfo::Grid(Box::new(info));
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn fixed(width: f32, height: f32) -> Style {
        Style {
            size: Size {
                width: Dimension::length(width),
                height: Dimension::length(height),
            },
            ..Style::DEFAULT
        }
    }

    /// Lays out the tree and returns how many leaves were not cached.
    fn compute(tree: &mut LayoutTree, root: NodeId) -> usize {
        let mut leaves = 0;
        tree.compute(root, [100., 100.], |input, _, style| {
            leaves += usize::from(input.run_mode == RunMode::PerformLayout);
            taffy::compute_leaf_layout(input, style, |_, _| 0., |_, _| Size::ZERO)
        });
        leaves
    }

    #[test]
    fn only_changed_paths_are_laid_out_again() {
        let mut tree = LayoutTree::default();
        let leaves = [10., 20.].map(|width| tree.insert(fixed(width, 10.), Some(1)));
        let parents = leaves.map(|leaf| {
            let parent = tree.insert(Style::default(), None);
            tree.set_children(parent, &[leaf]);
            parent
        });
        let root = tree.insert(fixed(100., 100.), None);
        tree.set_children(root, &parents);
        assert_eq!(compute(&mut tree, root), 2);
        assert_eq!(compute(&mut tree, root), 0);
        assert_eq!(tree.layout(parents[1]).location.x, 10.);
        tree.set_style(leaves[0], fixed(30., 10.));
        assert_eq!(compute(&mut tree, root), 1);
        assert_eq!(tree.layout(parents[1]).location.x, 30.);
    }

    #[test]
    fn a_child_moves_to_its_new_parent_and_removed_ids_are_reused() {
        let mut tree = LayoutTree::default();
        let child = tree.insert(fixed(10., 10.), None);
        let [first, second] = [(); 2].map(|()| tree.insert(Style::default(), None));
        let root = tree.insert(fixed(100., 100.), None);
        tree.set_children(root, &[first, second]);
        tree.set_children(first, &[child]);
        compute(&mut tree, root);
        assert_eq!(tree.layout(first).size.width, 10.);
        tree.set_children(second, &[child]);
        compute(&mut tree, root);
        assert_eq!(tree.layout(first).size.width, 0.);
        assert_eq!(tree.layout(second).size.width, 10.);

        tree.remove(second);
        assert_eq!(tree.node(child).parent, None);
        assert_eq!(tree.node(root).children, [first]);
        let reused = tree.insert(fixed(7., 7.), Some(9));
        assert_eq!(reused, second);
        assert!(tree.node(reused).children.is_empty());
        assert_eq!(tree.node(reused).parent, None);
    }
}
