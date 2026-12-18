use super::ApplyState;
use crate::engine::model::Model;
use crate::{protocol::Command, Result};

impl Model {
    /// Semantics, accessibility actions and announce/focus requests.
    pub(super) fn apply_accessibility(
        &mut self,
        command: &Command<'_>,
        state: &mut ApplyState,
    ) -> Result<()> {
        match command {
            Command::Semantics(id, semantics) => self.node_mut(*id)?.semantics = semantics.clone(),
            Command::AccessibilityActions(id, actions) => {
                self.node_mut(*id)?.accessibility_actions = actions.clone()
            }
            Command::Announce(id, ..) => {
                if *id != 0 {
                    state.accessibility_targets.push(*id);
                }
            }
            Command::AccessibilityFocus(id) => state.accessibility_targets.push(*id),
            _ => unreachable!("routed by apply_command"),
        }
        Ok(())
    }
}
