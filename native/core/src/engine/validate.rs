//! Checks a commit runs against the candidate model before any layout work.
//! Each one is transactional: an error leaves the committed state untouched.

use super::{
    layout::{MAX_CONTENT, UNKNOWN},
    model::at,
    Engine, Model,
};
use crate::{protocol::Kind, Error, Result};
use std::{collections::HashSet, sync::Arc};

impl Engine {
    /// Rejects changes the platform or the node's history cannot honour.
    pub(super) fn validate_changed(&self, model: &Model, changed: &HashSet<u32>) -> Result<()> {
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
        Ok(())
    }

    /// Background assets do not participate in layout, but decoding must still be transactional.
    pub(super) fn decode_backgrounds(
        &mut self,
        model: &Model,
        changed: &HashSet<u32>,
    ) -> Result<()> {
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
        Ok(())
    }

    /// Fixed-size image nodes may bypass Taffy's measurement callback. Decode
    /// changed assets before commit so invalid data cannot reach presentation.
    pub(super) fn decode_images(&mut self, model: &Model, changed: &HashSet<u32>) -> Result<()> {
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
        Ok(())
    }
}
