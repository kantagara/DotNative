//! Wrapping columns that are only limited by a maximum height.
//!
//! Taffy 0.17 sizes such a column with its items wrapped at the maximum, but then
//! treats that height as unknown and places every item in one overflowing line.
//! CSS wraps at the final height. The first layout already has the right size, so
//! the column is held at that size and laid out again.

use super::{layout_tree::LayoutTree, style::flex_direction, Model, Node};
use std::collections::HashMap;
use taffy::prelude::*;

/// Rounding tolerance of sums of item sizes, in logical units.
const EPSILON: f32 = 0.01;

pub(super) fn is_limited_column(node: &Node) -> bool {
    node.extended_layout.wrap != 0
        && node.extended_layout.max_height.is_some()
        && node.layout.height.is_none()
        && node.behavior.height_percent.is_none()
        && !node.advanced_layout.grid
        && node.kind.is_container()
        && matches!(
            flex_direction(node),
            FlexDirection::Column | FlexDirection::ColumnReverse
        )
}

/// Returns columns held by an earlier layout to their own styles.
pub(super) fn release(model: &Model, tree: &mut LayoutTree, ids: &HashMap<u32, NodeId>) {
    for id in &model.limited_columns {
        let Some(column) = ids.get(id).copied() else {
            continue;
        };
        if is_held(tree, column) {
            let node = &model.nodes[id];
            let mut style = tree.style(column).clone();
            style.size.height = Dimension::auto();
            style.flex_grow = node.layout.grow;
            style.flex_shrink = node.layout.shrink;
            tree.set_style(column, style);
        }
    }
}

/// Holds the outermost columns whose items did not wrap. True asks for another layout.
pub(super) fn hold(model: &Model, tree: &mut LayoutTree, ids: &HashMap<u32, NodeId>) -> bool {
    let mut unwrapped = vec![];
    for id in &model.limited_columns {
        if *id != model.root
            && ids.contains_key(id)
            && !is_held(tree, ids[id])
            && overflows(model, *id, tree, ids)
        {
            unwrapped.push(*id);
        }
    }
    for id in &unwrapped {
        // Wrapping an outer column can change the space of an inner one.
        let mut parent = model.parents.get(id);
        while parent.is_some_and(|parent| !unwrapped.contains(parent)) {
            parent = parent.and_then(|parent| model.parents.get(parent));
        }
        if parent.is_some() {
            continue;
        }
        let column = ids[id];
        let mut style = tree.style(column).clone();
        style.size.height = Dimension::length(tree.layout(column).size.height);
        // The height already includes the share of a parent column's free space.
        if parent_is_column(model, *id) {
            style.flex_grow = 0.;
            style.flex_shrink = 0.;
        }
        tree.set_style(column, style);
    }
    !unwrapped.is_empty()
}

fn is_held(tree: &LayoutTree, column: NodeId) -> bool {
    !tree.style(column).size.height.is_auto()
}

fn parent_is_column(model: &Model, id: u32) -> bool {
    model.parents.get(&id).is_some_and(|parent| {
        matches!(
            flex_direction(&model.nodes[parent]),
            FlexDirection::Column | FlexDirection::ColumnReverse
        )
    })
}

/// Whether all items share one line that is too high, or that was shrunk to fit.
fn overflows(model: &Model, id: u32, tree: &LayoutTree, ids: &HashMap<u32, NodeId>) -> bool {
    let node = &model.nodes[&id];
    let gap = node.advanced_layout.row_gap.unwrap_or(node.layout.gap);
    let (mut items, mut total, mut shrinks) = (0, -gap, false);
    let (mut start, mut end) = (f32::INFINITY, f32::NEG_INFINITY);
    for child in &node.children {
        let item = &model.nodes[child];
        if item.behavior.position == 1 || item.behavior.visibility == 2 {
            continue;
        }
        let layout = tree.layout(ids[child]);
        let height = layout.size.height + layout.margin.top + layout.margin.bottom;
        let top = layout.location.y - layout.margin.top;
        items += 1;
        total += height + gap;
        shrinks |= item.layout.shrink > 0.;
        start = start.min(top);
        end = end.max(top + height);
    }
    let [_, top, _, bottom] = node.padding();
    let space = tree.layout(ids[&id]).size.height - top - bottom;
    items > 1
        && end - start > total - EPSILON
        && (total > space + EPSILON || (shrinks && total > space - EPSILON))
}

#[cfg(test)]
#[allow(clippy::unwrap_used)]
mod tests {
    use crate::{engine::Engine, testing::BatchBuilder, RequireNativeMeasure};

    fn wrapping(b: &mut BatchBuilder, id: u32, max_height: f32) {
        let mut p = id.to_le_bytes().to_vec();
        for value in [0., 0., 0., 0., -1., -1., -1., max_height, -1f32] {
            p.extend(value.to_le_bytes());
        }
        p.extend([1, 0]);
        for _ in 0..4 {
            p.extend((-1f32).to_le_bytes());
        }
        b.op(16, &p);
    }

    #[test]
    fn only_existing_wrapping_columns_with_a_maximum_height_are_tracked() {
        let mut e = Engine::new(Box::new(RequireNativeMeasure));
        let mut b = BatchBuilder::default();
        b.viewport(100., 100.);
        for id in 1..=4 {
            b.create(id, 1);
        }
        b.children(1, &[2, 3, 4]).root(1);
        wrapping(&mut b, 2, 50.);
        wrapping(&mut b, 3, 50.);
        wrapping(&mut b, 4, -1.);
        e.flush(&b.finish()).unwrap();
        let tracked = |e: &Engine| e.model.limited_columns.iter().copied().collect::<Vec<_>>();
        assert_eq!(tracked(&e), [2, 3]);
        let mut b = BatchBuilder::default();
        wrapping(&mut b, 2, -1.);
        wrapping(&mut b, 4, 50.);
        b.children(1, &[2, 4]).delete(3);
        e.flush(&b.finish()).unwrap();
        assert_eq!(tracked(&e), [4]);
    }
}
