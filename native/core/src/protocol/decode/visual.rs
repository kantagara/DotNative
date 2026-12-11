//! Paint records: style, visual effects, gradients, decorations and images.
use super::super::{types::*, Command, Reader};
use crate::{Error, Result};

pub(super) fn style<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let style = Style {
        padding: payload.distance()?,
        background: payload.take(4)?.try_into().unwrap(),
        radius: payload.distance()?,
        foreground: payload.take(4)?.try_into().unwrap(),
        font_size: payload.distance()?,
    };
    if style.font_size == 0. {
        return Err(Error::Wire("zero font size"));
    }
    Ok(Command::Style(id, style))
}
pub(super) fn visual<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let visual = VisualStyle {
        opacity: payload.distance()?,
        border_width: payload.distance()?,
        border_color: payload.take(4)?.try_into().unwrap(),
        shadow_color: payload.take(4)?.try_into().unwrap(),
        shadow_blur: payload.distance()?,
        shadow_x: payload.finite()?,
        shadow_y: payload.finite()?,
        translate_x: payload.finite()?,
        translate_y: payload.finite()?,
        scale_x: payload.finite()?,
        scale_y: payload.finite()?,
        rotation: payload.finite()?,
        clip: match payload.u8()? {
            0 => false,
            1 => true,
            _ => return Err(Error::Wire("invalid clipping")),
        },
    };
    if visual.opacity > 1. {
        return Err(Error::Wire("invalid opacity"));
    }
    Ok(Command::Visual(id, visual))
}
pub(super) fn box_decoration<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let mask = payload.u8()?;
    if mask > 31 {
        return Err(Error::Wire("invalid box decoration mask"));
    }
    let mut radii = [0.; 4];
    for r in &mut radii {
        *r = payload.distance()?;
    }
    let mut borders = [None; 4];
    for (i, border) in borders.iter_mut().enumerate() {
        let width = payload.distance()?;
        let color = payload.take(4)?.try_into().unwrap();
        let style = payload.u8()?;
        if style > 2 {
            return Err(Error::Wire("invalid border line style"));
        }
        if mask & (2 << i) != 0 {
            *border = Some(BorderSide {
                width,
                color,
                style,
            });
        }
    }
    Ok(Command::BoxDecoration(
        id,
        BoxDecoration {
            corners: (mask & 1 != 0).then_some(radii),
            borders,
        },
    ))
}
pub(super) fn gradient<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let kind = payload.u8()?;
    let count = payload.u8()? as usize;
    let start = [payload.distance()?, payload.distance()?];
    let end = [payload.distance()?, payload.distance()?];
    if kind > 3
        || (kind == 0 && count != 0)
        || (kind != 0 && !(2..=64).contains(&count))
        || start.iter().chain(end.iter()).any(|v| *v > 1.)
        || (kind == 1 && start == end)
        || (kind == 2 && end[0] == 0.)
    {
        return Err(Error::Wire("invalid gradient"));
    }
    let mut stops: Vec<(f32, [u8; 4])> = Vec::with_capacity(count);
    for i in 0..count {
        let offset = payload.distance()?;
        let color = payload.take(4)?.try_into().unwrap();
        if offset > 1.
            || (i == 0 && offset != 0.)
            || (i > 0 && stops[i - 1].0 >= offset)
            || (i == count - 1 && offset != 1.)
        {
            return Err(Error::Wire("invalid gradient stops"));
        }
        stops.push((offset, color));
    }
    Ok(Command::Gradient(
        id,
        if kind == 0 {
            None
        } else {
            Some(Gradient {
                kind,
                start,
                end,
                stops,
            })
        },
    ))
}
pub(super) fn image<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let image_len = payload.u32()? as usize;
    if image_len == 0 || image_len > 8 * 1024 * 1024 {
        return Err(Error::Wire("invalid image length"));
    }
    let image = payload.take(image_len)?;
    crate::protocol::image_probe::check(image)?;
    Ok(Command::Image(id, image))
}
pub(super) fn image_fit<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let fit = payload.u8()?;
    if fit > 4 {
        return Err(Error::Wire("invalid image fit"));
    }
    Ok(Command::ImageFit(id, fit))
}
pub(super) fn image_tint<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let enabled = payload.u8()?;
    if enabled > 1 {
        return Err(Error::Wire("invalid image tint flag"));
    }
    let color: [u8; 4] = payload.take(4)?.try_into().unwrap();
    Ok(Command::ImageTint(id, (enabled == 1).then_some(color)))
}
pub(super) fn background_image<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let fit = payload.u8()?;
    let length = payload.u32()? as usize;
    if fit > 4 || length > 8 * 1024 * 1024 {
        return Err(Error::Wire("invalid background image"));
    }
    let image = payload.take(length)?;
    if !image.is_empty() {
        crate::protocol::image_probe::check(image)?;
    }
    Ok(Command::BackgroundImage(id, fit, image))
}
