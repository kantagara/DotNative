//! `Model::apply`: runs one parsed batch against a candidate model. The
//! dispatcher routes every command to its group's method; the groups live in
//! child modules and keep each command's validation message and ordering.

mod accessibility;
mod controls;
mod create;
mod fonts;
mod layout;
mod navigation;
mod scroll;
mod structure;
mod text;
mod validate;
mod visual;

use super::model::{Changes, Model};
use crate::ids::IdSet;
use crate::{protocol::Command, Result};

/// Per-batch bookkeeping shared by the command groups and the final checks.
#[derive(Default)]
pub(super) struct ApplyState {
    /// Nodes deleted by the current run of `Delete` commands (unlinked lazily).
    pub(super) deleted: IdSet,
    /// Nodes whose text or runs changed; their runs must still match the text.
    pub(super) rich_changed: IdSet,
    /// Reachable set cached while `deleted` is non-empty and parents are ambiguous.
    pub(super) live: Option<IdSet>,
    /// Nodes named by accessibility requests; they must exist after the batch.
    pub(super) accessibility_targets: Vec<u32>,
}

impl Model {
    pub(super) fn apply(&mut self, commands: &[Command<'_>]) -> Result<Changes> {
        self.changes = Changes::default();
        let start_root = self.root;
        let mut state = ApplyState::default();
        for (index, command) in commands.iter().enumerate() {
            crate::diagnostics::command(index);
            if !matches!(command, Command::Delete(_)) && !state.deleted.is_empty() {
                self.finish_deletes(&state.deleted);
                state.deleted.clear();
                state.live = None;
            }
            self.apply_command(command, &mut state)?;
        }
        self.finish_apply(commands, start_root, state)
    }

    /// Routes one command to the method of its group. The match has no
    /// wildcard, so a new command cannot be added without choosing a group.
    fn apply_command(&mut self, command: &Command<'_>, state: &mut ApplyState) -> Result<()> {
        match command {
            Command::Create(..) => self.apply_create(command),
            Command::Children(..) | Command::Root(_) | Command::Delete(_) => {
                self.apply_structure(command, state)
            }
            Command::Text(..) | Command::TextRuns(..) | Command::Typography(..) => {
                self.apply_text(command, state)
            }
            Command::Viewport(_)
            | Command::Layout(..)
            | Command::FlexShrink(..)
            | Command::ExtendedLayout(..)
            | Command::LayoutBehavior(..)
            | Command::AdvancedLayout(..)
            | Command::LayoutDirection(..)
            | Command::ObserveLayout(..) => self.apply_layout(command),
            Command::Style(..)
            | Command::Visual(..)
            | Command::Projection(..)
            | Command::BoxDecoration(..)
            | Command::ZIndex(..)
            | Command::Gradient(..)
            | Command::Image(..)
            | Command::BackgroundImage(..)
            | Command::ImageTint(..)
            | Command::ImageFit(..)
            | Command::MirrorInRtl(..) => self.apply_visual(command),
            Command::Scroll(..)
            | Command::ScrollPosition(..)
            | Command::ScrollAnchor(..)
            | Command::ScrollAxis(..)
            | Command::VirtualList(_)
            | Command::Refresh(..) => self.apply_scroll(command),
            Command::Header(..)
            | Command::HeaderOpacity(..)
            | Command::BottomNavigation(..)
            | Command::DesktopNavigation(..)
            | Command::NavigationTransition(..)
            | Command::BackInterception(..)
            | Command::Modal(..) => self.apply_navigation(command),
            Command::Control(..)
            | Command::TextInput(..)
            | Command::Enabled(..)
            | Command::NativeControl(_)
            | Command::PlatformView(..)
            | Command::Gestures(..)
            | Command::SwipeActions(..) => self.apply_controls(command),
            Command::RegisterFont(..)
            | Command::FontReference(..)
            | Command::FontSource(..)
            | Command::FontVariations(..) => self.apply_fonts(command),
            Command::Semantics(..)
            | Command::AccessibilityActions(..)
            | Command::Announce(..)
            | Command::AccessibilityFocus(_) => self.apply_accessibility(command, state),
        }
    }
}
