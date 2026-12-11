use super::{model::at, Engine, Model};
use crate::protocol::Kind;
use crate::{Error, Result};
use std::collections::{HashMap, HashSet};
use taffy::prelude::*;

/// Everything outside the node itself that shapes a node's Taffy style. When it
/// matches the context a tree was built with, only changed nodes are restyled.
#[derive(Clone, Debug, PartialEq)]
pub(super) struct LayoutContext {
    pub(super) viewport: [f32; 2],
    pub(super) root: u32,
    pub(super) bottom_safe_area: f32,
    pub(super) root_owns_bottom: bool,
    pub(super) bar_height: f32,
    pub(super) scrollbar_width: f32,
    pub(super) navigation_viewport: [f32; 2],
    /// (page or page child, bottom inset, subtract navigation bar).
    pub(super) pages: Vec<(u32, f32, bool)>,
}

impl Engine {
    pub(super) fn layout_context(&mut self, model: &Model) -> LayoutContext {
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

    /// Rejects non-finite geometry. Subtrees with no changes since the active
    /// layout and an identical frame there were already verified and are skipped.
    pub(super) fn verify_finite(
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
pub(super) const UNKNOWN: Size<Option<f32>> = Size {
    width: None,
    height: None,
};
pub(super) const MAX_CONTENT: Size<AvailableSpace> = Size {
    width: AvailableSpace::MaxContent,
    height: AvailableSpace::MaxContent,
};
