//! Opcode dispatch: routes one record payload to its family decoder.
use super::{Command, Reader};
use crate::{Error, Result};

mod accessibility;
mod controls;
mod layout;
mod navigation;
mod node;
mod text;
mod visual;

/// Decodes the payload of one record. The caller checks that the payload was
/// consumed completely afterwards.
pub(super) fn command<'a>(
    opcode: u8,
    payload: &mut Reader<'a>,
    payload_len: usize,
) -> Result<Command<'a>> {
    Ok(match opcode {
        1 => node::create(payload)?,
        2 => node::text(payload)?,
        3 => visual::style(payload)?,
        4 => node::children(payload, payload_len)?,
        5 => Command::Root(payload.u32()?),
        6 => Command::Delete(payload.id()?),
        7 => Command::Viewport([payload.distance()?, payload.distance()?]),
        8 => layout::layout(payload)?,
        9 => controls::control(payload)?,
        10 => visual::image(payload)?,
        11 => navigation::header(payload)?,
        12 => navigation::scroll_mode(payload)?,
        13 => navigation::header_opacity(payload)?,
        14 => Command::FlexShrink(payload.id()?, payload.distance()?),
        15 => navigation::scroll_axis(payload)?,
        16 => layout::extended_layout(payload)?,
        17 => visual::visual(payload)?,
        18 => text::typography(payload)?,
        19 => layout::layout_behavior(payload)?,
        20 => layout::advanced_layout(payload)?,
        39 => text::register_font(payload)?,
        40 => Command::FontReference(payload.id()?, payload.id()?),
        30 => text::font_source(payload)?,
        29 => text::font_variations(payload)?,
        28 => text::text_runs(payload)?,
        27 => node::enabled(payload)?,
        26 => visual::box_decoration(payload)?,
        25 => visual::background_image(payload)?,
        24 => visual::image_tint(payload)?,
        23 => visual::image_fit(payload)?,
        22 => Command::ZIndex(payload.id()?, payload.i32()?),
        21 => visual::gradient(payload)?,
        33 => navigation::desktop_navigation(payload)?,
        37 => Command::VirtualList(payload.id()?),
        36 => Command::ObserveLayout(payload.id()?, payload.u32()?),
        35 => navigation::scroll_position(payload)?,
        34 => controls::text_input(payload)?,
        32 => navigation::bottom_navigation(payload)?,
        31 => navigation::navigation_transition(payload)?,
        38 => node::projection(payload)?,
        41 => node::platform_view(payload)?,
        42 => navigation::scroll_anchor(payload)?,
        50 => accessibility::semantics(payload)?,
        51 => accessibility::accessibility_actions(payload)?,
        52 => accessibility::announce(payload)?,
        53 => Command::AccessibilityFocus(payload.id()?),
        55 => navigation::modal(payload)?,
        56 => navigation::back_interception(payload)?,
        60..=62 => {
            let bytes = payload.take(payload_len)?;
            match crate::gestures::parse(opcode, bytes)? {
                (id, crate::gestures::Payload::Gestures(value)) => Command::Gestures(id, value),
                (id, crate::gestures::Payload::Refresh(value)) => Command::Refresh(id, value),
                (id, crate::gestures::Payload::SwipeActions(value)) => {
                    Command::SwipeActions(id, value)
                }
            }
        }
        65..=73 => Command::NativeControl(crate::native_controls::parse(
            opcode,
            payload.take(payload_len)?,
        )?),
        75 => layout::layout_direction(payload)?,
        76 => layout::mirror_in_rtl(payload)?,
        _ => return Err(Error::Wire("unknown opcode")),
    })
}
