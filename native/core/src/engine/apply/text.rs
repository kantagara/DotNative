use super::ApplyState;
use crate::engine::model::Model;
use crate::{
    protocol::{Command, Kind},
    Error, Result,
};
use std::sync::Arc;

impl Model {
    /// `Text`, `TextRuns` and `Typography`.
    pub(super) fn apply_text(
        &mut self,
        command: &Command<'_>,
        state: &mut ApplyState,
    ) -> Result<()> {
        match command {
            Command::Text(id, text) => {
                state.rich_changed.insert(*id);
                let n = self.node_mut(*id)?;
                if n.kind.is_container() && n.kind != Kind::NavigationPage {
                    return Err(Error::Tree("container cannot have text"));
                }
                n.text = Arc::from(*text);
            }
            Command::TextRuns(id, runs) => {
                state.rich_changed.insert(*id);
                let node = self.node_mut(*id)?;
                if node.kind != Kind::Text {
                    return Err(Error::Tree("text runs require Text"));
                }
                node.text_runs = Arc::from(runs.clone());
            }
            Command::Typography(id, style) => self.node_mut(*id)?.typography = style.clone(),
            _ => unreachable!("routed by apply_command"),
        }
        Ok(())
    }
}
