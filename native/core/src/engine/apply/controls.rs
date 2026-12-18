use crate::engine::model::{at, Model};
use crate::{
    protocol::{Command, Kind},
    Error, Result,
};
use std::sync::Arc;

impl Model {
    /// Interactive control state, native controls, platform views and gestures.
    pub(super) fn apply_controls(&mut self, command: &Command<'_>) -> Result<()> {
        match command {
            Command::TextInput(id, input) => {
                let n = self.node_mut(*id)?;
                if n.kind != Kind::TextField {
                    return Err(Error::Tree("text input options on incompatible node"));
                }
                n.text_input = *input;
            }
            Command::Control(id, control) => {
                let n = self.node_mut(*id)?;
                if !matches!(
                    n.kind,
                    Kind::TextField
                        | Kind::Switch
                        | Kind::Slider
                        | Kind::RadioButton
                        | Kind::Navigation
                ) {
                    return Err(Error::Tree("control props on incompatible node"));
                }
                if n.kind == Kind::RadioButton && control.value != 0. && control.value != 1. {
                    return Err(Error::Tree("radio selection must be boolean"));
                }
                n.control = control.clone();
            }
            Command::NativeControl(command) => self.apply_native_control(command)?,
            Command::PlatformView(id, name) => {
                let n = self.node_mut(*id)?;
                if n.kind != Kind::PlatformView {
                    return Err(Error::Tree("platform view type requires a platform view"));
                }
                n.platform_view = Arc::from(*name);
            }
            Command::Enabled(id, value) => {
                let node = self.node_mut(*id)?;
                if !matches!(
                    node.kind,
                    Kind::Button
                        | Kind::TextField
                        | Kind::Switch
                        | Kind::Slider
                        | Kind::RadioButton
                        | Kind::BottomNavigationBar
                        | Kind::DesktopNavigation
                ) {
                    return Err(Error::Tree("enabled requires interactive control"));
                }
                node.enabled = *value;
            }
            Command::Gestures(id, gestures) => self.node_mut(*id)?.gestures = *gestures,
            Command::SwipeActions(id, actions) => {
                let n = self.node_mut(*id)?;
                if matches!(
                    n.kind,
                    Kind::ScrollView
                        | Kind::Navigation
                        | Kind::NavigationPage
                        | Kind::NavigationHeader
                        | Kind::BottomNavigationBar
                        | Kind::DesktopNavigation
                ) {
                    return Err(Error::Tree("swipe actions on incompatible node"));
                }
                n.swipe_actions = Arc::new(actions.clone());
            }
            _ => unreachable!("routed by apply_command"),
        }
        Ok(())
    }

    fn apply_native_control(
        &mut self,
        command: &crate::native_controls::ControlCommand<'_>,
    ) -> Result<()> {
        use crate::native_controls::Target;
        match command.target() {
            Target::Mutate(id) => {
                let n = self.node_mut(id)?;
                crate::native_controls::apply(command, n.kind, &mut n.widget)
                    .map_err(|error| at(id, error))?;
            }
            Target::WebView(id) => {
                if self.nodes.get(&id).is_none_or(|n| n.kind != Kind::WebView) {
                    return Err(at(id, Error::Tree("web command requires a web view")));
                }
            }
            Target::Anchor(id) => {
                if id != 0 && !self.nodes.contains_key(&id) {
                    return Err(at(id, Error::Tree("unknown dialog anchor")));
                }
            }
            Target::None => (),
        }
        Ok(())
    }
}
