//! Checks and bookkeeping that run once after the last command of a batch.

use super::ApplyState;
use crate::engine::{
    model::{at, Changes, Model},
    wrap::is_limited_column,
};
use crate::{
    protocol::{Command, Kind},
    Error, Result,
};
use std::{collections::HashSet, sync::Arc};

impl Model {
    /// Finishes a batch: unlinks pending deletes, validates the result,
    /// resolves tree state and stamps new revisions. Check order is part of
    /// the error contract.
    pub(super) fn finish_apply(
        &mut self,
        commands: &[Command<'_>],
        start_root: u32,
        state: ApplyState,
    ) -> Result<Changes> {
        crate::diagnostics::commands_done();
        self.finish_deletes(&state.deleted);
        if state
            .accessibility_targets
            .iter()
            .any(|id| !self.nodes.contains_key(id))
        {
            return Err(Error::Tree("accessibility request targets a missing node"));
        }
        if self.root != start_root {
            self.changes.full = true;
        }
        self.validate_special()?;
        self.bump_font_revision(commands)?;
        self.validate_font_families()?;
        self.validate_rich_text(state.rich_changed)?;
        if self.changes.full {
            self.resolve_all()?;
        } else {
            self.resolve_changed()?;
        }
        self.track_limited_columns();
        self.assign_revisions();
        Ok(std::mem::take(&mut self.changes))
    }

    fn track_limited_columns(&mut self) {
        for id in &self.changes.ids {
            if self
                .nodes
                .get(id)
                .is_some_and(|node| is_limited_column(node))
            {
                self.limited_columns.insert(*id);
            } else {
                self.limited_columns.remove(id);
            }
        }
    }

    /// Navigation-shaped nodes are few; validate all of them because their
    /// rules depend on the root and on sibling kinds.
    // `control.value` is checked to be >= 1 and integral right before the `as usize`, which
    // saturates for floats, so the comparison with the child count stays exact.
    #[allow(clippy::cast_possible_truncation, clippy::cast_sign_loss)]
    fn validate_special(&self) -> Result<()> {
        for id in &self.special {
            let node = &self.nodes[id];
            if node.kind == Kind::DesktopNavigation
                && (node.children.len() != 1
                    || !(180. ..=1000.).contains(&node.desktop_navigation.width)
                    || node.desktop_navigation.selected < -1
                    || usize::try_from(node.desktop_navigation.selected)
                        .is_ok_and(|selected| selected >= node.desktop_navigation.items.len()))
            {
                return Err(at(*id, Error::Tree("invalid desktop navigation")));
            }
            if node.kind == Kind::BottomNavigationBar
                && (!(2..=5).contains(&node.bottom_navigation.items.len())
                    || node.bottom_navigation.selected >= node.bottom_navigation.items.len())
            {
                return Err(at(*id, Error::Tree("invalid bottom navigation")));
            }
            if node.kind == Kind::Navigation
                && (!self.hosts_window_navigation(*id)
                    || node.children.is_empty()
                    || node.control.value < 1.
                    || node.control.focus_revision > 2
                    || node.control.value.fract() != 0.
                    || node.control.value as usize > node.children.len()
                    || node
                        .children
                        .iter()
                        .any(|child| self.nodes[child].kind != Kind::NavigationPage))
            {
                return Err(at(*id, Error::Tree("invalid navigation root")));
            }
            // A modal host owns exactly one content subtree and is presented by
            // the platform above its owner; it can never be the window root.
            if node.kind == Kind::ModalHost
                && (node.children.len() != 1
                    || *id == self.root
                    || (node.modal.style == 1 && node.modal.detents.is_empty()))
            {
                return Err(at(*id, Error::Tree("invalid modal host")));
            }
        }
        Ok(())
    }

    /// A registered family can change how every node naming it resolves, so
    /// only those nodes are re-measured; other typography stays cached.
    fn bump_font_revision(&mut self, commands: &[Command<'_>]) -> Result<()> {
        let families: Vec<Arc<str>> = commands
            .iter()
            .filter_map(|c| match c {
                Command::FontSource(_, Some(asset)) | Command::RegisterFont(_, asset) => {
                    Some(asset.family.clone())
                }
                _ => None,
            })
            .collect();
        if !families.is_empty() {
            self.font_revision = self
                .font_revision
                .checked_add(1)
                .ok_or(Error::Tree("font revision overflow"))?;
            let uses = |family: &str| families.iter().any(|f| f.eq_ignore_ascii_case(family));
            let ids: Vec<_> = self
                .nodes
                .iter()
                .filter(|(_, n)| {
                    uses(&n.typography.family)
                        || n.text_runs.iter().any(|run| uses(&run.family))
                        || n.font_asset.as_ref().is_some_and(|a| uses(&a.family))
                })
                .map(|(id, _)| *id)
                .collect();
            let revision = self.font_revision;
            for id in ids {
                self.node_mut(id)?.font_revision = revision;
            }
        }
        Ok(())
    }

    fn validate_font_families(&self) -> Result<()> {
        for id in &self.changes.ids {
            let Some(node) = self.nodes.get(id) else {
                continue;
            };
            if let Some(asset) = &node.font_asset {
                if !asset.family.eq_ignore_ascii_case(&node.typography.family) {
                    return Err(at(
                        *id,
                        Error::Tree("font source and typography families differ"),
                    ));
                }
            }
        }
        Ok(())
    }

    fn validate_rich_text(&self, rich_changed: HashSet<u32>) -> Result<()> {
        for id in rich_changed {
            let Some(node) = self.nodes.get(&id) else {
                continue;
            };
            if !node.text_runs.is_empty()
                && node
                    .text_runs
                    .iter()
                    .map(|r| r.text.as_str())
                    .collect::<String>()
                    != node.text.as_ref()
            {
                return Err(at(id, Error::Tree("text runs must match node text")));
            }
        }
        Ok(())
    }

    /// Every changed node still present gets a new engine-wide unique revision,
    /// in id order.
    fn assign_revisions(&mut self) {
        let mut changed: Vec<u32> = self
            .changes
            .ids
            .iter()
            .copied()
            .filter(|id| self.nodes.contains_key(id))
            .collect();
        changed.sort_unstable();
        for id in changed {
            self.revision += 1;
            let revision = self.revision;
            // Already unique in this candidate model: no additional clone.
            Arc::make_mut(
                self.nodes
                    .get_mut(&id)
                    .expect("filtered by contains_key above"),
            )
            .revision = revision;
        }
    }
}
