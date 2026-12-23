//! Navigation, header, scrolling and modal records.
use super::super::{types::*, Command, Reader};
use crate::{Error, Result};

pub(super) fn header<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let flags = payload.u32()?;
    let leading = payload.u32()? as usize;
    let trailing = payload.u32()? as usize;
    if flags > 15 || leading > 32 || trailing > 32 || leading + trailing > 32 {
        return Err(Error::Wire("invalid header options"));
    }
    let mut actions = Vec::with_capacity(leading + trailing);
    for _ in 0..leading + trailing {
        let title_len = payload.u32()? as usize;
        let title = std::str::from_utf8(payload.take(title_len)?)
            .map_err(|_| Error::Wire("invalid header UTF8"))?;
        if title.trim().is_empty() {
            return Err(Error::Wire("empty header action"));
        }
        actions.push(std::sync::Arc::from(title));
    }
    Ok(Command::Header(
        id,
        HeaderOptions {
            visible: flags & 1 != 0,
            back_visible: flags & 2 != 0,
            can_pop: flags & 4 != 0,
            large_title: flags & 8 != 0,
            opacity: 1.,
            leading,
            actions,
        },
    ))
}
pub(super) fn scroll_mode<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let mode = payload.u8()?;
    if mode > 1 {
        return Err(Error::Wire("invalid nested scroll mode"));
    }
    Ok(Command::Scroll(id, mode == 1))
}
pub(super) fn header_opacity<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let opacity = payload.distance()?;
    if opacity > 1. {
        return Err(Error::Wire("invalid header opacity"));
    }
    Ok(Command::HeaderOpacity(id, opacity))
}
pub(super) fn scroll_axis<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let axis = payload.u8()?;
    if axis > 1 {
        return Err(Error::Wire("invalid scroll axis"));
    }
    Ok(Command::ScrollAxis(id, axis))
}
pub(super) fn navigation_transition<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let kind = payload.u8()?;
    let duration = payload.distance()?;
    let easing = payload.u8()?;
    if kind > 3
        || easing > 3
        || !duration.is_finite()
        || !(0. ..=10.).contains(&duration)
        || (kind != 3 && duration == 0.)
    {
        return Err(Error::Wire("invalid navigation transition"));
    }
    Ok(Command::NavigationTransition(id, kind, duration, easing))
}
pub(super) fn bottom_navigation<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let selected = payload.u32()? as usize;
    let count = payload.u32()? as usize;
    if !(2..=5).contains(&count) || selected >= count {
        return Err(Error::Wire("invalid bottom navigation selection/count"));
    }
    let mut items = Vec::with_capacity(count);
    for _ in 0..count {
        let icon = payload.u32()?;
        let len = payload.u32()? as usize;
        let label =
            std::str::from_utf8(payload.take(len)?).map_err(|_| Error::Wire("invalid tab UTF8"))?;
        if icon > 4 || label.trim().is_empty() {
            return Err(Error::Wire("invalid tab item"));
        }
        items.push((icon, std::sync::Arc::from(label)));
    }
    Ok(Command::BottomNavigation(
        id,
        BottomNavigation { selected, items },
    ))
}
pub(super) fn desktop_navigation<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let selected = payload.i32()?;
    let open = payload.u32()?;
    let width = payload.distance()?;
    let count = payload.u32()? as usize;
    let theme = payload.u32()?;
    if theme > 2
        || count > 256
        || selected < -1
        || usize::try_from(selected).is_ok_and(|selected| selected >= count)
        || open > 1
        || !(180. ..=1000.).contains(&width)
    {
        return Err(Error::Wire("invalid desktop navigation"));
    }
    let mut strings = Vec::new();
    for _ in 0..1 + count * 2 {
        let len = payload.u32()? as usize;
        let value = std::str::from_utf8(payload.take(len)?)
            .map_err(|_| Error::Wire("invalid sidebar UTF8"))?;
        strings.push(std::sync::Arc::<str>::from(value));
    }
    let title = strings.remove(0);
    let items = strings
        .chunks_exact(2)
        .map(|v| (v[0].clone(), v[1].clone()))
        .collect();
    Ok(Command::DesktopNavigation(
        id,
        DesktopNavigation {
            theme,
            selected,
            open: open != 0,
            width,
            title,
            items,
        },
    ))
}
pub(super) fn scroll_position<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let revision = payload.u32()?;
    let offset = payload.distance()?;
    let observe = payload.u8()?;
    if observe > 1 {
        return Err(Error::Wire("invalid scroll observation"));
    }
    Ok(Command::ScrollPosition(id, revision, offset, observe != 0))
}
pub(super) fn scroll_anchor<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    Ok(Command::ScrollAnchor(
        payload.id()?,
        ScrollAnchor {
            jump: payload.u32()?,
            shift: payload.finite()?,
            tolerance: payload.finite()?,
            end: payload.flag("invalid scroll anchor")?,
        },
    ))
}
pub(super) fn modal<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let style = payload.u8()?;
    let flags = payload.u8()?;
    let selected = payload.u8()?;
    let count = payload.u8()? as usize;
    if style > 1 || flags & !ModalOptions::FLAG_MASK != 0 || count > 8 {
        return Err(Error::Wire("invalid modal options"));
    }
    let mut detents = Vec::with_capacity(count);
    for _ in 0..count {
        let kind = payload.u8()?;
        let value = payload.finite()?;
        let valid = match kind {
            0 | 1 => value == 0.,
            2 => value > 0. && value <= 100_000.,
            _ => false,
        };
        if !valid {
            return Err(Error::Wire("invalid sheet detent"));
        }
        detents.push((kind, value));
    }
    if (style == 0 && (count != 0 || selected != 0))
        || (style == 1 && (count == 0 || selected as usize >= count))
    {
        return Err(Error::Wire("invalid modal detents"));
    }
    Ok(Command::Modal(
        id,
        ModalOptions {
            style,
            flags,
            selected,
            detents,
        },
    ))
}
pub(super) fn back_interception<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let intercept = match payload.u8()? {
        0 => false,
        1 => true,
        _ => return Err(Error::Wire("invalid back interception")),
    };
    Ok(Command::BackInterception(id, intercept))
}
