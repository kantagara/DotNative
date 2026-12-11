//! Control value and text input records.
use super::super::{types::*, Command, Reader};
use crate::{Error, Result};

pub(super) fn control<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let value = payload.control_value()?;
    let minimum = payload.control_value()?;
    let maximum = payload.control_value()?;
    let focus_revision = payload.u32()?;
    let focus = payload.u32()?;
    let placeholder_len = payload.u32()? as usize;
    if minimum >= maximum || value < minimum || value > maximum || focus > 1 {
        return Err(Error::Wire("invalid control range"));
    }
    let placeholder = std::str::from_utf8(payload.take(placeholder_len)?)
        .map_err(|_| Error::Wire("invalid placeholder UTF8"))?;
    Ok(Command::Control(
        id,
        ControlProperties {
            value,
            minimum,
            maximum,
            focus_revision,
            focus_requested: focus == 1,
            placeholder: std::sync::Arc::from(placeholder),
        },
    ))
}
pub(super) fn text_input<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let input = TextInputOptions {
        keyboard: payload.u8()?,
        action: payload.u8()?,
        capitalization: payload.u8()?,
        autofill: payload.u8()?,
        flags: payload.u8()?,
        placeholder_color: if payload.at_end() {
            None
        } else {
            Some(payload.take(4)?.try_into().unwrap())
        },
    };
    if input.keyboard > 5
        || input.action > 5
        || input.capitalization > 3
        || input.autofill > 5
        || input.flags > 7
        || (input.password() || input.keyboard != 0) && input.multiline()
    {
        return Err(Error::Wire("invalid text input options"));
    }
    Ok(Command::TextInput(id, input))
}
