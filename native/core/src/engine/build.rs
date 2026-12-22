//! Builds the candidate Taffy tree for a commit: restyles what changed against
//! the spare generation, runs layout through the native measurer and verifies
//! the result. Nothing here touches the active generation.

use super::{
    layout::LayoutContext, layout_tree::LayoutTree, model::at, style::layout_style, wrap, Engine,
    Generation, Model, Node,
};
use crate::{protocol::Kind, Error, Result};
use std::{
    collections::{HashMap, HashSet},
    sync::Arc,
};
use taffy::{prelude::*, LayoutInput};

/// A laid-out candidate, ready to become the active generation.
pub(super) struct Built {
    pub(super) tree: LayoutTree,
    pub(super) ids: HashMap<u32, NodeId>,
    pub(super) context: LayoutContext,
    /// Nodes changed between the active generation and the candidate model.
    pub(super) since_active: HashSet<u32>,
}

/// Page sizing taken from the layout context, keyed by node.
struct Pages {
    bottom_insets: HashMap<u32, f32>,
    content: HashMap<u32, bool>,
}

impl Engine {
    /// Lays out `model` on top of the spare generation (or a copy of the
    /// active one). A failure drops the spare; the active tree is untouched
    /// and seeds the next attempt.
    pub(super) fn build_layout(&mut self, model: &Model, changed: &HashSet<u32>) -> Result<Built> {
        // Nodes whose committed state differs from the active layout's model.
        let mut since_active = changed.clone();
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
        assert_changes_tracked(model, &baseline, &since_baseline);
        unlink_removed(model, &baseline, &since_baseline, &mut tree, &mut ids)?;
        // Scroll pages fill the navigation viewport. UIKit animates their
        // adjusted content inset together with large/inline header transitions.
        // Subtracting a static bar height here gives the two pages incompatible
        // geometry while the native header is still animating.
        let context = self.layout_context(model);
        let restyle_all = baseline_context.as_ref() != Some(&context);
        let mut targets: Vec<u32> = if restyle_all {
            model.nodes.keys().copied().collect()
        } else {
            since_baseline
                .iter()
                .copied()
                .filter(|id| model.nodes.contains_key(id))
                .collect()
        };
        // Moving into or out of a grid changes the style of an unchanged child.
        if !restyle_all {
            for id in &since_baseline {
                let Some(parent) = model.nodes.get(id) else {
                    continue;
                };
                let grid = parent.advanced_layout.grid;
                if baseline.nodes.get(id).is_some_and(|old| {
                    old.children == parent.children && old.advanced_layout.grid == grid
                }) {
                    continue;
                }
                targets.extend(parent.children.iter().copied().filter(|child| {
                    !since_baseline.contains(child) && parent_is_grid(&baseline, *child) != grid
                }));
            }
        }
        restyle(model, &baseline, &context, &targets, &mut tree, &mut ids);
        link_children(model, &baseline, &since_baseline, &mut tree, &ids);
        if model.root != 0 {
            wrap::release(model, &mut tree, &ids);
            self.compute(model, &mut tree, ids[&model.root])?;
            while wrap::hold(model, &mut tree, &ids) {
                self.compute(model, &mut tree, ids[&model.root])?;
            }
            let check_all = restyle_all || self.context.as_ref() != Some(&context);
            self.verify_finite(model, &tree, &ids, &since_active, check_all)?;
        }
        Ok(Built {
            tree,
            ids,
            context,
            since_active,
        })
    }

    /// Runs Taffy with the native leaf measurer.
    fn compute(&mut self, model: &Model, tree: &mut LayoutTree, root: NodeId) -> Result<()> {
        #[cfg(test)]
        {
            self.layout_passes += 1;
        }
        let mut failure = None;
        tree.compute(root, model.viewport, |input, id, style| {
            let mut output = taffy::compute_leaf_layout(
                input,
                style,
                // No DotNative style produces a calc() value.
                |_, _| 0.,
                |known, available| {
                    // A native measurer may leave a pending JNI exception. Once
                    // it fails, do not make additional native calls in this batch.
                    let Some(id) = id.filter(|_| failure.is_none()) else {
                        return Size::ZERO;
                    };
                    self.measure_leaf(model, id, known, available)
                        .unwrap_or_else(|error| {
                            failure = Some(error);
                            Size::ZERO
                        })
                },
            );
            if let Some(id) = id {
                apply_absolute_ratio(&model.nodes[&id], &input, &mut output.size);
            }
            output
        });
        match failure {
            Some(error) => Err(error),
            None => Ok(()),
        }
    }

    /// Native size of one leaf. Text and button sizes depend only on the
    /// measured content and the question, so they come from the content cache
    /// whenever any node with that content was asked the same question.
    fn measure_leaf(
        &mut self,
        model: &Model,
        id: u32,
        known: Size<Option<f32>>,
        available: Size<AvailableSpace>,
    ) -> Result<Size<f32>> {
        // Taffy reports a known size of the whole box and an available size of its
        // content. Padding wider than a container leaves a negative content size.
        let [left, top, right, bottom] = model.nodes[&id].padding();
        let known = Size {
            width: known.width.map(|width| (width - left - right).max(0.)),
            height: known.height.map(|height| (height - top - bottom).max(0.)),
        };
        let available = available.map(|space| match space {
            AvailableSpace::Definite(value) => AvailableSpace::Definite(value.max(0.)),
            other => other,
        });
        let node = &model.nodes[&id];
        let pure = matches!(node.kind, Kind::Text | Kind::Button) && !self.measured.bypassed();
        let intrinsic = pure && self.measure.width_only_text_measurement();
        let query = if intrinsic {
            let width = known
                .width
                .map_or(available.width, AvailableSpace::Definite);
            (
                Size {
                    width: None,
                    height: None,
                },
                Size {
                    width,
                    height: AvailableSpace::MaxContent,
                },
            )
        } else {
            (known, available)
        };
        let answer = |size: Size<f32>| {
            if intrinsic {
                Size {
                    width: known.width.unwrap_or(size.width),
                    height: known.height.unwrap_or(size.height),
                }
            } else {
                size
            }
        };
        let mut content = 0;
        if pure {
            let (token, size) = self.measured.get(id, node, &query);
            if let Some(size) = size {
                return Ok(answer(size));
            }
            content = token;
        }
        match self
            .measure
            .measure_content(node, content, query.0, query.1)
        {
            Ok(size)
                if size.width.is_finite()
                    && size.height.is_finite()
                    && size.width >= 0.
                    && size.height >= 0. =>
            {
                if pure {
                    self.measured.insert(id, node, query, size);
                }
                Ok(answer(size))
            }
            Ok(size) => {
                eprintln!("Invalid native measurement: node {id}, kind {:?}, known {known:?}, available {available:?}, result {size:?}", model.nodes[&id].kind);
                Err(at(id, Error::Measurement("invalid measured size")))
            }
            Err(error) => Err(at(id, error)),
        }
    }

    /// Deleted nodes release their entries; rejected candidates may leave
    /// entries for nodes that never committed, so the map is also bounded.
    pub(super) fn prune_measured(&mut self, model: &Model, since_active: &HashSet<u32>) {
        for id in since_active {
            if !model.nodes.contains_key(id) {
                self.measured.forget(*id);
            }
        }
        self.measured
            .retain_nodes(model.nodes.len(), |id, resolved| {
                model
                    .nodes
                    .get(&id)
                    .is_some_and(|node| Arc::ptr_eq(node, resolved))
            });
    }
}

/// Taffy 0.17 asks an absolutely positioned leaf for its content size and does not
/// apply the aspect ratio to the answer. The width then decides the height, as in CSS.
fn apply_absolute_ratio(node: &Node, input: &LayoutInput, size: &mut Size<f32>) {
    let Some(ratio) = node.behavior.aspect_ratio else {
        return;
    };
    if node.behavior.position != 1
        || input.sizing_mode != taffy::SizingMode::ContentSize
        || input.known_dimensions.height.is_some()
    {
        return;
    }
    let limits = &node.extended_layout;
    let [left, _, right, _] = node.padding();
    let width = size
        .width
        .min(limits.max_width.unwrap_or(f32::INFINITY))
        .max(limits.min_width.unwrap_or(0.))
        .max(left + right);
    size.height = size.height.max(width / ratio);
}

#[cfg(debug_assertions)]
fn assert_changes_tracked(model: &Model, baseline: &Model, since_baseline: &HashSet<u32>) {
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

/// Unlinks removed hierarchies first, before reparenting/removing Taffy IDs.
fn unlink_removed(
    model: &Model,
    baseline: &Model,
    since_baseline: &HashSet<u32>,
    tree: &mut LayoutTree,
    ids: &mut HashMap<u32, NodeId>,
) -> Result<()> {
    for id in since_baseline {
        let Some(old) = baseline.nodes.get(id) else {
            continue;
        };
        if model
            .nodes
            .get(id)
            .is_none_or(|new| new.children != old.children)
        {
            tree.set_children(ids[id], &[]);
        }
    }
    for id in since_baseline {
        if baseline.nodes.contains_key(id) && !model.nodes.contains_key(id) {
            tree.remove(ids.remove(id).ok_or(Error::Tree("missing layout node"))?);
        }
    }
    Ok(())
}

/// Recomputes the Taffy style of every target, creating leaves for new nodes
/// and marking nodes whose measured content changed dirty.
fn restyle(
    model: &Model,
    baseline: &Model,
    context: &LayoutContext,
    targets: &[u32],
    tree: &mut LayoutTree,
    ids: &mut HashMap<u32, NodeId>,
) {
    let mut pages = Pages {
        bottom_insets: HashMap::new(),
        content: HashMap::new(),
    };
    for (id, inset, subtract) in &context.pages {
        pages.bottom_insets.insert(*id, *inset);
        pages.content.insert(*id, *subtract);
    }
    for id in targets {
        let node = &model.nodes[id];
        let style = node_style(model, *id, context, &pages);
        if let Some(taffy_id) = ids.get(id).copied() {
            if tree.style(taffy_id) != &style {
                tree.set_style(taffy_id, style);
            }
            if baseline
                .nodes
                .get(id)
                .is_some_and(|old| content_changed(old, node))
            {
                tree.mark_dirty(taffy_id);
            }
        } else {
            let measured = (!node.kind.is_container()).then_some(*id);
            ids.insert(*id, tree.insert(style, measured));
        }
    }
}

/// Whether a leaf's native measurement may differ between the two states.
fn content_changed(old: &Node, node: &Node) -> bool {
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
}

fn parent_is_grid(model: &Model, id: u32) -> bool {
    model
        .parents
        .get(&id)
        .and_then(|parent| model.nodes.get(parent))
        .is_some_and(|parent| parent.advanced_layout.grid)
}

/// The Taffy style of node `id`, with navigation page, modal and safe-area
/// sizing from the layout context applied.
fn node_style(model: &Model, id: u32, context: &LayoutContext, pages: &Pages) -> taffy::Style {
    let node = &model.nodes[&id];
    let mut root_viewport = model.viewport;
    if context.bottom_safe_area > 0.
        && id == model.root
        && node.kind != Kind::Navigation
        && !context.root_owns_bottom
    {
        root_viewport[1] = (root_viewport[1] - context.bottom_safe_area).max(0.);
    }
    let mut style = layout_style(
        node,
        id == model.root,
        root_viewport,
        parent_is_grid(model, id),
    );
    style.scrollbar_width = context.scrollbar_width;
    let navigation_viewport = context.navigation_viewport;
    if node.kind == Kind::Navigation && id != model.root {
        style.size = Size {
            width: Dimension::length(navigation_viewport[0]),
            height: Dimension::length(navigation_viewport[1]),
        };
    }
    if node.kind == Kind::NavigationPage || pages.content.contains_key(&id) {
        if node.kind == Kind::NavigationPage {
            style.position = Position::Absolute;
        }
        style.size = Size {
            width: Dimension::length(navigation_viewport[0]),
            height: Dimension::length(
                (navigation_viewport[1]
                    - pages.bottom_insets.get(&id).copied().unwrap_or(0.)
                    - if pages.content.get(&id).copied().unwrap_or(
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
    style
}

/// Re-links Taffy children of every changed node whose child list differs.
fn link_children(
    model: &Model,
    baseline: &Model,
    since_baseline: &HashSet<u32>,
    tree: &mut LayoutTree,
    ids: &HashMap<u32, NodeId>,
) {
    for id in since_baseline {
        let Some(node) = model.nodes.get(id) else {
            continue;
        };
        if baseline
            .nodes
            .get(id)
            .is_none_or(|old| old.children != node.children)
        {
            let children: Vec<_> = node.children.iter().map(|id| ids[id]).collect();
            tree.set_children(ids[id], &children);
        }
    }
}

#[cfg(test)]
mod cell_tests {
    use super::*;
    use crate::engine::Measure;
    use crate::testing::BatchBuilder;
    use std::{cell::Cell, rc::Rc};

    struct CellMeasure(Rc<Cell<usize>>);

    impl Measure for CellMeasure {
        fn width_only_text_measurement(&self) -> bool {
            true
        }
        fn measure(
            &mut self,
            _: &Node,
            known: Size<Option<f32>>,
            available: Size<AvailableSpace>,
        ) -> Result<Size<f32>> {
            assert_eq!(
                known,
                Size {
                    width: None,
                    height: None
                }
            );
            assert_eq!(available.height, AvailableSpace::MaxContent);
            self.0.set(self.0.get() + 1);
            Ok(Size {
                width: 12.,
                height: if available.width == AvailableSpace::Definite(80.) {
                    20.
                } else {
                    40.
                },
            })
        }
    }

    #[test]
    fn reuse_intrinsic_cell_size_but_preserve_each_requests_constraints() {
        let calls = Rc::new(Cell::new(0));
        let mut engine = Engine::new(Box::new(CellMeasure(calls.clone())));
        let mut batch = BatchBuilder::default();
        batch
            .viewport(300., 200.)
            .create(1, 2)
            .text(1, "cell")
            .root(1);
        engine.flush(&batch.finish()).expect("mount test cell");
        let model = engine.model.clone();
        let start = calls.get();
        let mut ask = |width, height, w, h| {
            engine
                .measure_leaf(
                    &model,
                    1,
                    Size { width, height },
                    Size {
                        width: AvailableSpace::Definite(w),
                        height: AvailableSpace::Definite(h),
                    },
                )
                .expect("measure test cell")
        };
        assert_eq!(
            ask(Some(80.), Some(33.), 10., 55.),
            Size {
                width: 80.,
                height: 33.
            }
        );
        assert_eq!(
            ask(None, None, 80., 90.),
            Size {
                width: 12.,
                height: 20.
            }
        );
        assert_eq!(ask(Some(80.), None, 40., 30.).height, 20.);
        assert_eq!(calls.get(), start + 1);
        assert_eq!(ask(None, None, 40., 30.).height, 40.);
        assert_eq!(calls.get(), start + 2);
    }
}
