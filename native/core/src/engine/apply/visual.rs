use crate::engine::model::Model;
use crate::{
    protocol::{Command, Kind},
    Error, Result,
};

impl Model {
    /// Paint, image and background commands.
    pub(super) fn apply_visual(&mut self, command: &Command<'_>) -> Result<()> {
        match command {
            Command::Style(id, style) => self.node_mut(*id)?.style = *style,
            Command::Visual(id, style) => self.node_mut(*id)?.visual = *style,
            Command::Projection(id, matrix) => self.node_mut(*id)?.projection = *matrix,
            Command::BoxDecoration(id, value) => self.node_mut(*id)?.decoration = *value,
            Command::ZIndex(id, value) => {
                self.node_mut(*id)?.z_index = *value;
                self.changes.z_changed.push(*id);
            }
            Command::Gradient(id, gradient) => {
                let node = self.node_mut(*id)?;
                if !node.kind.is_container() {
                    return Err(Error::Tree("gradient requires a container"));
                }
                node.gradient = gradient.clone();
            }
            Command::Image(id, image) => {
                let n = self.node_mut(*id)?;
                if n.kind != Kind::Image {
                    return Err(Error::Tree("image data on incompatible node"));
                }
                n.image = crate::engine::blobs::intern(image);
            }
            Command::BackgroundImage(id, fit, image) => {
                let node = self.node_mut(*id)?;
                if !node.kind.is_container() {
                    return Err(Error::Tree("background image requires a container"));
                }
                node.background_image = crate::engine::blobs::intern(image);
                node.background_fit = *fit;
            }
            Command::ImageTint(id, tint) => {
                let node = self.node_mut(*id)?;
                if node.kind != Kind::Image {
                    return Err(Error::Tree("image tint requires an image"));
                }
                node.image_tint = *tint;
            }
            Command::ImageFit(id, fit) => {
                let node = self.node_mut(*id)?;
                if node.kind != Kind::Image {
                    return Err(Error::Tree("image fit requires an image"));
                }
                node.image_fit = *fit;
            }
            Command::MirrorInRtl(id, mirror) => {
                let node = self.node_mut(*id)?;
                if !matches!(node.kind, Kind::Image | Kind::Icon) {
                    return Err(Error::Tree("RTL mirroring requires an image or icon"));
                }
                node.mirror_in_rtl = *mirror;
            }
            _ => unreachable!("routed by apply_command"),
        }
        Ok(())
    }
}
