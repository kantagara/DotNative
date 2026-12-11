//! Node lifecycle, tree and identity records.
use super::super::{types::*, Command, Reader};
use crate::{Error, Result};

pub(super) fn create<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let kind = match payload.u8()? {
        1 => Kind::VStack,
        2 => Kind::Text,
        3 => Kind::Button,
        4 => Kind::ScrollView,
        5 => Kind::TextField,
        6 => Kind::Switch,
        7 => Kind::Slider,
        8 => Kind::Image,
        9 => Kind::Icon,
        10 => Kind::Navigation,
        11 => Kind::NavigationPage,
        12 => Kind::RadioButton,
        13 => Kind::NavigationHeader,
        14 => Kind::BottomNavigationBar,
        15 => Kind::DesktopNavigation,
        16 => Kind::PlatformView,
        17 => Kind::ModalHost,
        18 => Kind::Picker,
        19 => Kind::DatePicker,
        20 => Kind::WebView,
        _ => return Err(Error::Wire("unknown node kind")),
    };
    Ok(Command::Create(id, kind))
}
pub(super) fn text<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let count = payload.u32()? as usize;
    let text =
        std::str::from_utf8(payload.take(count)?).map_err(|_| Error::Wire("invalid UTF-8"))?;
    Ok(Command::Text(id, text))
}
pub(super) fn children<'a>(payload: &mut Reader<'a>, payload_len: usize) -> Result<Command<'a>> {
    let id = payload.id()?;
    let count = payload.u32()? as usize;
    if count != payload_len.saturating_sub(8) / 4 {
        return Err(Error::Wire("child count mismatch"));
    }
    let mut children = Vec::with_capacity(count);
    for _ in 0..count {
        children.push(payload.id()?);
    }
    Ok(Command::Children(id, children))
}
pub(super) fn enabled<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let enabled = payload.u8()?;
    if enabled > 1 {
        return Err(Error::Wire("invalid enabled flag"));
    }
    Ok(Command::Enabled(id, enabled != 0))
}
pub(super) fn projection<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let mut matrix = [0.; 16];
    for value in &mut matrix {
        *value = payload.finite()?;
    }
    Ok(Command::Projection(id, matrix))
}
pub(super) fn platform_view<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let count = payload.u32()? as usize;
    let name =
        std::str::from_utf8(payload.take(count)?).map_err(|_| Error::Wire("invalid UTF-8"))?;
    if !crate::platform_view::valid_type(name) {
        return Err(Error::Wire("invalid platform view type"));
    }
    Ok(Command::PlatformView(id, name))
}
