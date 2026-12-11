use crate::engine::model::Model;
use crate::{
    protocol::{Command, Kind},
    Error, Result,
};
use std::sync::Arc;

impl Model {
    /// Font registration and per-node font selection.
    pub(super) fn apply_fonts(&mut self, command: &Command<'_>) -> Result<()> {
        match command {
            Command::RegisterFont(key, asset) => {
                if self.font_assets.contains_key(key) {
                    return Err(Error::Tree("font registration key already exists"));
                }
                if self.font_assets.len() >= 64
                    || self
                        .font_assets
                        .values()
                        .map(|font| font.data.len())
                        .sum::<usize>()
                        + asset.data.len()
                        > 32 * 1024 * 1024
                {
                    return Err(Error::Tree("font registration budget exceeded"));
                }
                self.font_assets.insert(*key, asset.clone());
            }
            Command::FontReference(id, key) => {
                let asset = self
                    .font_assets
                    .get(key)
                    .cloned()
                    .ok_or(Error::Tree("unknown font registration key"))?;
                let node = self.node_mut(*id)?;
                if !matches!(
                    node.kind,
                    Kind::Text | Kind::Button | Kind::TextField | Kind::RadioButton
                ) {
                    return Err(Error::Tree("font reference requires textual control"));
                }
                node.font_asset = Some(asset);
            }
            Command::FontSource(id, asset) => {
                let node = self.node_mut(*id)?;
                if !matches!(
                    node.kind,
                    Kind::Text | Kind::Button | Kind::TextField | Kind::RadioButton
                ) {
                    return Err(Error::Tree("font source requires textual control"));
                }
                node.font_asset = asset.clone();
            }
            Command::FontVariations(id, axes) => {
                let node = self.node_mut(*id)?;
                if !matches!(
                    node.kind,
                    Kind::Text | Kind::Button | Kind::TextField | Kind::RadioButton
                ) {
                    return Err(Error::Tree("font axes require a textual control"));
                }
                node.font_axes = Arc::from(axes.clone());
            }
            _ => unreachable!("routed by apply_command"),
        }
        Ok(())
    }
}
