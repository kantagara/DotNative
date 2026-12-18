use crate::engine::model::Model;
use crate::{protocol::Command, Result};

impl Model {
    /// Viewport, box-model and flow commands, and layout observation.
    pub(super) fn apply_layout(&mut self, command: &Command<'_>) -> Result<()> {
        match command {
            Command::Viewport(viewport) => self.viewport = *viewport,
            Command::Layout(id, layout) => {
                let n = self.node_mut(*id)?;
                let shrink = n.layout.shrink;
                n.layout = *layout;
                n.layout.shrink = shrink;
            }
            Command::FlexShrink(id, shrink) => self.node_mut(*id)?.layout.shrink = *shrink,
            Command::ExtendedLayout(id, layout) => self.node_mut(*id)?.extended_layout = *layout,
            Command::LayoutBehavior(id, style) => self.node_mut(*id)?.behavior = *style,
            Command::AdvancedLayout(id, style) => {
                self.node_mut(*id)?.advanced_layout = style.clone();
                self.changes.flow.push(*id);
            }
            Command::LayoutDirection(0, direction) => {
                self.base_flow = if *direction == 2 { 2 } else { 1 };
                if self.root != 0 {
                    self.changes.flow.push(self.root);
                }
            }
            Command::LayoutDirection(id, direction) => {
                self.node_mut(*id)?.advanced_layout.flow = *direction;
                self.changes.flow.push(*id);
            }
            Command::ObserveLayout(id, revision) => {
                self.node_mut(*id)?.layout_observer = *revision;
                if *revision == 0 {
                    self.observers.remove(id);
                } else {
                    self.observers.insert(*id);
                }
            }
            _ => unreachable!("routed by apply_command"),
        }
        Ok(())
    }
}
