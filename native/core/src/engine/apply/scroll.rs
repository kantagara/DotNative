use crate::engine::model::Model;
use crate::{
    protocol::{Command, Kind},
    Error, Result,
};

impl Model {
    /// Scroll view policy, position, axis, virtualisation and refresh control.
    pub(super) fn apply_scroll(&mut self, command: &Command<'_>) -> Result<()> {
        match command {
            Command::Scroll(id, contain) => {
                let n = self.node_mut(*id)?;
                if n.kind != Kind::ScrollView {
                    return Err(Error::Tree("scroll policy requires scroll node"));
                }
                n.contain_scroll = *contain;
            }
            Command::VirtualList(id) => {
                let node = self.node_mut(*id)?;
                if node.kind != Kind::ScrollView {
                    return Err(Error::Tree("virtual list requires ScrollView"));
                }
                node.virtual_list = true;
            }
            Command::ScrollPosition(id, revision, offset, observe) => {
                let n = self.node_mut(*id)?;
                if n.kind != Kind::ScrollView {
                    return Err(Error::Tree("scroll position requires ScrollView"));
                }
                n.scroll_position = (*revision, *offset, *observe);
            }
            Command::ScrollAnchor(id, anchor) => {
                let n = self.node_mut(*id)?;
                if !n.virtual_list {
                    return Err(Error::Tree("scroll anchor requires a virtual list"));
                }
                n.scroll_anchor = Some(*anchor);
            }
            Command::ScrollAxis(id, axis) => {
                let n = self.node_mut(*id)?;
                if n.kind != Kind::ScrollView {
                    return Err(Error::Tree("scroll axis requires scroll node"));
                }
                n.scroll_axis = *axis;
            }
            Command::Refresh(id, refresh) => {
                let n = self.node_mut(*id)?;
                if n.kind != Kind::ScrollView {
                    return Err(Error::Tree("refresh control requires ScrollView"));
                }
                n.refresh = *refresh;
            }
            _ => unreachable!("routed by apply_command"),
        }
        Ok(())
    }
}
