//! Typography, rich text runs and font records.
use super::super::{types::*, Command, Reader};
use crate::{Error, Result};

pub(super) fn typography<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let weight = payload.u16()?;
    let italic = payload.u8()?;
    let alignment = payload.u8()?;
    let max_lines = payload.u32()? as i32;
    let overflow = payload.u8()?;
    let letter_spacing = payload.finite()?;
    let line_height = payload.distance()?;
    let decoration = payload.u8()?;
    let count = payload.u32()? as usize;
    if decoration > 3
        || count > 4096
        || !(100..=900).contains(&weight)
        || weight % 100 != 0
        || italic > 1
        || alignment > 5
        || max_lines < -1
        || overflow > 5
    {
        return Err(Error::Wire("invalid typography"));
    }
    let family =
        std::str::from_utf8(payload.take(count)?).map_err(|_| Error::Wire("invalid font UTF8"))?;
    if family.contains('\0') {
        return Err(Error::Wire("invalid font family"));
    }
    Ok(Command::Typography(
        id,
        TypographyStyle {
            family: std::sync::Arc::from(family),
            weight,
            italic: italic == 1,
            alignment,
            max_lines,
            overflow,
            letter_spacing,
            line_height,
            decoration,
        },
    ))
}
pub(super) fn text_runs<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let count = payload.u32()? as usize;
    if count > 256 {
        return Err(Error::Wire("too many text runs"));
    }
    let mut runs = Vec::with_capacity(count);
    for _ in 0..count {
        let count = payload.u32()? as usize;
        let text = std::str::from_utf8(payload.take(count)?)
            .map_err(|_| Error::Wire("invalid run UTF-8"))?
            .to_owned();
        let mask = payload.u8()?;
        let font_size = payload.distance()?;
        let foreground = payload.take(4)?.try_into().unwrap();
        let weight = u16::from_le_bytes(payload.take(2)?.try_into().unwrap());
        let italic = payload.u8()?;
        let decoration = payload.u8()?;
        let count = payload.u32()? as usize;
        if count > 4096 {
            return Err(Error::Wire("run font family too long"));
        }
        let family = std::str::from_utf8(payload.take(count)?)
            .map_err(|_| Error::Wire("invalid run family"))?
            .to_owned();
        if mask > 63
            || font_size == 0.
            || !(100..=900).contains(&weight)
            || weight % 100 != 0
            || italic > 1
            || decoration > 3
            || family.contains('\0')
        {
            return Err(Error::Wire("invalid text run style"));
        }
        runs.push(TextRun {
            text,
            mask,
            font_size,
            foreground,
            weight,
            italic: italic != 0,
            family,
            decoration,
        });
    }
    Ok(Command::TextRuns(id, runs))
}
pub(super) fn font_variations<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let count = payload.u8()?;
    if count > 16 {
        return Err(Error::Wire("too many font axes"));
    }
    let mut axes = Vec::with_capacity(count as usize);
    for _ in 0..count {
        let tag: [u8; 4] = payload.take(4)?.try_into().unwrap();
        let value = f32::from_le_bytes(payload.take(4)?.try_into().unwrap());
        if !tag.iter().all(u8::is_ascii_alphanumeric)
            || !value.is_finite()
            || axes.iter().any(|(old, _)| *old == tag)
        {
            return Err(Error::Wire("invalid font axis"));
        }
        axes.push((tag, value));
    }
    axes.sort_by_key(|(tag, _)| *tag);
    Ok(Command::FontVariations(id, axes))
}
pub(super) fn font_source<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let family_size = payload.u32()? as usize;
    if family_size > 4096 {
        return Err(Error::Wire("font family too long"));
    }
    let family = std::str::from_utf8(payload.take(family_size)?)
        .map_err(|_| Error::Wire("font family UTF-8"))?;
    let size = payload.u32()? as usize;
    if size > 8 * 1024 * 1024 {
        return Err(Error::Wire("font asset too large"));
    }
    let data = payload.take(size)?;
    let asset = if size == 0 {
        if !family.is_empty() {
            return Err(Error::Wire("font reset family must be empty"));
        }
        None
    } else {
        Some(crate::font_assets::FontAsset::new(family, data)?)
    };
    Ok(Command::FontSource(id, asset))
}
pub(super) fn register_font<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let key = payload.id()?;
    let family_size = payload.u32()? as usize;
    if family_size > 4096 {
        return Err(Error::Wire("font family too long"));
    }
    let family = std::str::from_utf8(payload.take(family_size)?)
        .map_err(|_| Error::Wire("font family UTF-8"))?;
    let size = payload.u32()? as usize;
    if size > 8 * 1024 * 1024 {
        return Err(Error::Wire("font asset too large"));
    }
    Ok(Command::RegisterFont(
        key,
        crate::font_assets::FontAsset::new(family, payload.take(size)?)?,
    ))
}
