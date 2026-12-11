use crate::engine::model::Model;
use crate::{
    protocol::{Command, Kind},
    Error, Result,
};

impl Model {
    /// Navigation pages, headers, tab bars, desktop shells and modal hosts.
    pub(super) fn apply_navigation(&mut self, command: &Command<'_>) -> Result<()> {
        match command {
            Command::HeaderOpacity(id, opacity) => {
                let n = self.node_mut(*id)?;
                if !matches!(n.kind, Kind::NavigationPage | Kind::NavigationHeader) {
                    return Err(Error::Tree("header opacity requires navigation"));
                }
                n.header.opacity = *opacity;
            }
            Command::DesktopNavigation(id, sidebar) => {
                let n = self.node_mut(*id)?;
                if n.kind != Kind::DesktopNavigation {
                    return Err(Error::Tree("sidebar on incompatible node"));
                }
                n.desktop_navigation = sidebar.clone();
            }
            Command::BottomNavigation(id, tabs) => {
                let n = self.node_mut(*id)?;
                if n.kind != Kind::BottomNavigationBar {
                    return Err(Error::Tree("tabs on incompatible node"));
                }
                n.bottom_navigation = tabs.clone();
            }
            Command::Header(id, header) => {
                let n = self.node_mut(*id)?;
                if !matches!(n.kind, Kind::NavigationPage | Kind::NavigationHeader) {
                    return Err(Error::Tree("header requires a navigation page or toolbar"));
                }
                let opacity = n.header.opacity;
                n.header = header.clone();
                n.header.opacity = opacity;
            }
            Command::NavigationTransition(id, kind, duration, easing) => {
                let n = self.node_mut(*id)?;
                if n.kind != Kind::Navigation {
                    return Err(Error::Tree("transition requires navigation"));
                }
                n.navigation_transition = *kind;
                n.navigation_duration = *duration;
                n.navigation_easing = *easing;
            }
            Command::Modal(id, options) => {
                let n = self.node_mut(*id)?;
                if n.kind != Kind::ModalHost {
                    return Err(Error::Tree("modal options require a modal host"));
                }
                n.modal = options.clone();
            }
            Command::BackInterception(id, intercept) => {
                let n = self.node_mut(*id)?;
                if n.kind != Kind::Navigation {
                    return Err(Error::Tree("back interception requires navigation"));
                }
                n.back_intercept = *intercept;
            }
            _ => unreachable!("routed by apply_command"),
        }
        Ok(())
    }
}
