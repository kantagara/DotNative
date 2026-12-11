use super::ApplyState;
use crate::engine::model::{at, Model};
use crate::{protocol::Command, Error, Result};

impl Model {
    /// `Children`, `Root` and `Delete`: the shape of the tree.
    pub(super) fn apply_structure(
        &mut self,
        command: &Command<'_>,
        state: &mut ApplyState,
    ) -> Result<()> {
        match command {
            Command::Children(id, children) => {
                if let Some(missing) = children
                    .iter()
                    .find(|child| !self.nodes.contains_key(*child))
                {
                    return Err(at(*missing, Error::Tree("missing child")));
                }
                let n = self.node_mut(*id)?;
                if !n.kind.is_container() {
                    return Err(Error::Tree("leaf cannot have children"));
                }
                if n.children != *children {
                    let old = std::mem::replace(&mut n.children, children.clone());
                    self.relink(*id, &old, children);
                }
            }
            Command::Root(id) => {
                if *id != 0 && !self.nodes.contains_key(id) {
                    return Err(Error::Tree("missing root"));
                }
                self.root = *id;
            }
            Command::Delete(id) => {
                if state.deleted.contains(id)
                    || *id == self.root
                    || self
                        .nodes
                        .get(id)
                        .ok_or(Error::Tree("unknown node ID"))?
                        .children
                        .iter()
                        .any(|child| !state.deleted.contains(child))
                {
                    return Err(Error::Tree("delete requires non-root leaf"));
                }
                if self.attached(*id, &mut state.live)? {
                    return Err(Error::Tree("delete of attached node"));
                }
                // Defer physical unlinking until the end of the deletion run.
                state.deleted.insert(*id);
            }
            _ => unreachable!("routed by apply_command"),
        }
        Ok(())
    }
}
