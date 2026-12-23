//! `Engine::commit`: applies a parsed batch to a candidate model, validates it
//! and commits only a fully laid-out tree. Old state survives errors.

use super::{build::Built, Engine, Generation, Model};
use crate::{
    protocol::{Command, Kind},
    Result,
};

impl Engine {
    pub(super) fn commit(&mut self, commands: &[Command<'_>]) -> Result<()> {
        let actions: Vec<_> = commands
            .iter()
            .filter_map(|command| match command {
                Command::NativeControl(control) => control.action(),
                _ => None,
            })
            .collect();
        let mut model = self.model.clone();
        let changes = model.apply(commands).inspect_err(|_| {
            crate::diagnostics::describe_command(commands);
        })?;
        let full = changes.full;
        let changed = &changes.ids;
        self.validate_changed(&model, changed)?;
        self.decode_backgrounds(&model, changed)?;
        if !self.needs_layout(commands, &model) {
            self.note_presentation_commit(&model, &changes.ids, full);
            self.model = model;
            self.dirty_since_layout.extend(changes.ids);
            self.queue_actions(actions);
            crate::mark_committed();
            #[cfg(test)]
            self.check_commit();
            return Ok(());
        }
        self.decode_images(&model, changed)?;
        let built = self.build_layout(&model, changed)?;
        self.prune_measured(&model, &built.since_active);
        self.note_layout_commit(&model, &built, &changes.ids, full);
        self.swap_generation(model, built, actions);
        #[cfg(test)]
        self.check_commit();
        Ok(())
    }

    /// Presentation-only commits keep the active layout and the spare's
    /// original baseline paired. A later geometry batch still reconciles
    /// against the generation that actually produced that spare tree.
    fn needs_layout(&self, commands: &[Command<'_>], model: &Model) -> bool {
        commands.iter().any(|command| match command {
            Command::Scroll(..)
            | Command::Projection(..)
            | Command::Visual(..)
            | Command::Gradient(..)
            | Command::ZIndex(..)
            | Command::ImageFit(..)
            | Command::ImageTint(..)
            | Command::BackgroundImage(..)
            | Command::BoxDecoration(..)
            | Command::Enabled(..)
            | Command::NavigationTransition(..)
            | Command::BottomNavigation(..)
            | Command::DesktopNavigation(..)
            | Command::ScrollPosition(..)
            | Command::ScrollAnchor(..)
            | Command::ObserveLayout(..)
            | Command::VirtualList(..)
            | Command::PlatformView(..)
            | Command::Semantics(..)
            | Command::AccessibilityActions(..)
            | Command::Announce(..)
            | Command::AccessibilityFocus(..)
            | Command::Modal(..)
            | Command::BackInterception(..)
            | Command::Gestures(..)
            | Command::Refresh(..)
            | Command::SwipeActions(..) => false,
            Command::NativeControl(command) => command.affects_layout(),
            Command::Control(id, _) => {
                let old = self.model.nodes.get(id);
                let new = model.nodes.get(id);
                match (old, new) {
                    (Some(old), Some(new)) => {
                        new.kind == Kind::TextField
                            && old.control.placeholder != new.control.placeholder
                    }
                    _ => true,
                }
            }
            Command::HeaderOpacity(id, _) => {
                match (self.model.nodes.get(id), model.nodes.get(id)) {
                    (Some(old), Some(new)) => {
                        new.kind == Kind::NavigationPage
                            && (old.header.opacity == 1.) != (new.header.opacity == 1.)
                    }
                    _ => true,
                }
            }
            // Header visibility/title mode and native metrics can change page
            // geometry. Keep these conservative until metrics are explicit.
            _ => true,
        })
    }

    /// Makes the candidate the active generation; the previous one becomes the
    /// spare that seeds the next layout.
    fn swap_generation(
        &mut self,
        model: Model,
        built: Built,
        actions: Vec<crate::native_controls::Action>,
    ) {
        self.dirty_since_layout.clear();
        self.spare = Some(Generation {
            model: std::mem::replace(&mut self.model, model),
            tree: std::mem::replace(&mut self.tree, built.tree),
            ids: std::mem::replace(&mut self.ids, built.ids),
            context: self.context.replace(built.context),
            delta: built.since_active,
        });
        self.queue_actions(actions);
        crate::mark_committed();
    }
}
