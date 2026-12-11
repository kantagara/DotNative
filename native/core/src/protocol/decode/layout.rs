//! Layout, grid and flow-direction records.
use super::super::{types::*, Command, Reader};
use crate::{Error, Result};

pub(super) fn layout<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let layout = LayoutStyle {
        width: payload.layout_dimension()?,
        height: payload.layout_dimension()?,
        gap: payload.distance()?,
        grow: payload.distance()?,
        shrink: 0.,
        direction: payload.u8()?,
        main_alignment: payload.u8()?,
        cross_alignment: payload.u8()?,
    };
    if layout.direction > 1
        || layout.main_alignment > 5
        || layout.cross_alignment > 5
        || payload.u8()? != 0
    {
        return Err(Error::Wire("invalid layout flags"));
    }
    Ok(Command::Layout(id, layout))
}
pub(super) fn extended_layout<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let layout = ExtendedLayout {
        margin: [
            payload.finite()?,
            payload.finite()?,
            payload.finite()?,
            payload.finite()?,
        ],
        min_width: payload.dimension()?,
        min_height: payload.dimension()?,
        max_width: payload.dimension()?,
        max_height: payload.dimension()?,
        basis: payload.dimension()?,
        wrap: payload.u8()?,
        align_self: payload.u8()?,
        padding: [
            payload.dimension()?,
            payload.dimension()?,
            payload.dimension()?,
            payload.dimension()?,
        ],
    };
    if layout.wrap > 2
        || layout.align_self > 4
        || layout
            .padding
            .iter()
            .any(|v| v.is_some() != layout.padding[0].is_some())
        || matches!((layout.min_width, layout.max_width), (Some(min), Some(max)) if min > max)
        || matches!((layout.min_height, layout.max_height), (Some(min), Some(max)) if min > max)
    {
        return Err(Error::Wire("invalid extended layout"));
    }
    Ok(Command::ExtendedLayout(id, layout))
}
pub(super) fn layout_behavior<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let width_percent = payload.dimension()?;
    let height_percent = payload.dimension()?;
    let aspect_ratio = payload.dimension()?;
    let position = payload.u8()?;
    let visibility = payload.u8()?;
    let mask = payload.u8()?;
    if position > 1 || visibility > 2 || mask > 15 || payload.u8()? != 0 || aspect_ratio == Some(0.)
    {
        return Err(Error::Wire("invalid layout behavior"));
    }
    let mut insets = [None; 4];
    for (i, inset) in insets.iter_mut().enumerate() {
        let value = payload.finite()?;
        if mask & (1 << i) != 0 {
            *inset = Some(value);
        }
    }
    Ok(Command::LayoutBehavior(
        id,
        LayoutBehavior {
            width_percent,
            height_percent,
            aspect_ratio,
            position,
            visibility,
            insets,
        },
    ))
}
pub(super) fn advanced_layout<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let flow = payload.u8()?;
    let align_content = payload.u8()?;
    let reverse = payload.u8()?;
    let grid = payload.u8()?;
    let row_gap = payload.dimension()?;
    let column_gap = payload.dimension()?;
    let mut values = [0.; 6];
    for v in &mut values {
        *v = payload.finite()?;
    }
    let mask = payload.u8()?;
    if flow > 2 || align_content > 7 || reverse > 1 || grid > 1 || mask > 63 || payload.u8()? != 0 {
        return Err(Error::Wire("invalid advanced layout flags"));
    }
    let mut logical = [None; 6];
    for i in 0..6 {
        if mask & (1 << i) != 0 {
            logical[i] = Some(values[i]);
        }
    }
    if logical[2].is_some_and(|v| v < 0.) || logical[3].is_some_and(|v| v < 0.) {
        return Err(Error::Wire("negative logical padding"));
    }
    let column = payload.u16()?;
    let column_span = payload.u16()?;
    let row = payload.u16()?;
    let row_span = payload.u16()?;
    let columns = payload.u16()? as usize;
    let rows = payload.u16()? as usize;
    if column > 128
        || row > 128
        || !(1..=128).contains(&column_span)
        || !(1..=128).contains(&row_span)
        || column as u32 + column_span as u32 > 129
        || row as u32 + row_span as u32 > 129
        || columns > 128
        || rows > 128
        || (grid == 0 && columns + rows != 0)
        || payload.u16()? != 0
    {
        return Err(Error::Wire("invalid grid bounds"));
    }
    let mut tracks = Vec::with_capacity(columns + rows);
    for _ in 0..columns + rows {
        let unit = payload.u8()?;
        let value = payload.distance()?;
        if unit > 3 || (unit == 0 && value != 0.) || (unit == 3 && value == 0.) {
            return Err(Error::Wire("invalid grid track"));
        }
        tracks.push(GridTrack { unit, value });
    }
    let row_tracks = tracks.split_off(columns);
    Ok(Command::AdvancedLayout(
        id,
        AdvancedLayout {
            flow,
            align_content,
            reverse: reverse != 0,
            grid: grid != 0,
            row_gap,
            column_gap,
            logical,
            column,
            column_span,
            row,
            row_span,
            columns: tracks,
            rows: row_tracks,
        },
    ))
}
pub(super) fn layout_direction<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let target = payload.u32()?;
    let direction = payload.u8()?;
    if direction > 2 {
        return Err(Error::Wire("invalid layout direction"));
    }
    Ok(Command::LayoutDirection(target, direction))
}
pub(super) fn mirror_in_rtl<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let mirror = payload.u8()?;
    if mirror > 1 {
        return Err(Error::Wire("invalid RTL mirroring flag"));
    }
    Ok(Command::MirrorInRtl(id, mirror != 0))
}
