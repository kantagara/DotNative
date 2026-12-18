//! Accessibility semantics, actions and announcements.
use super::super::{types::*, Command, Reader};
use crate::{Error, Result};

pub(super) fn semantics<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let fixed = payload.take(6)?;
    let (role, heading, checked, expanded, flags, live) =
        (fixed[0], fixed[1], fixed[2], fixed[3], fixed[4], fixed[5]);
    let sort_key = payload.finite()?;
    if role > Semantics::MAX_ROLE
        || heading > 6
        || (heading != 0 && role != 2)
        || checked > 3
        || expanded > 2
        || flags & !63 != 0
        || live > 2
        || (flags & Semantics::SORT_KEY == 0 && sort_key != 0.)
    {
        return Err(Error::Wire("invalid semantics"));
    }
    let mut text = || -> Result<std::sync::Arc<str>> {
        let len = payload.u32()? as usize;
        if len > 4096 {
            return Err(Error::Wire("semantic text too long"));
        }
        let value =
            std::str::from_utf8(payload.take(len)?).map_err(|_| Error::Wire("invalid UTF-8"))?;
        if value.contains('\0') {
            return Err(Error::Wire("semantic text contains NUL"));
        }
        Ok(std::sync::Arc::from(value))
    };
    let (label, hint, value) = (text()?, text()?, text()?);
    Ok(Command::Semantics(
        id,
        Semantics {
            role,
            heading,
            checked,
            expanded,
            flags,
            live,
            sort_key,
            label,
            hint,
            value,
        },
    ))
}
pub(super) fn accessibility_actions<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.id()?;
    let standard = payload.u8()?;
    let count = payload.u8()? as usize;
    if standard & !7 != 0 || count > 32 {
        return Err(Error::Wire("invalid accessibility actions"));
    }
    let mut custom: Vec<std::sync::Arc<str>> = Vec::with_capacity(count);
    for _ in 0..count {
        let len = payload.u32()? as usize;
        if len > 256 {
            return Err(Error::Wire("accessibility action name too long"));
        }
        let name =
            std::str::from_utf8(payload.take(len)?).map_err(|_| Error::Wire("invalid UTF-8"))?;
        if name.trim().is_empty()
            || name.contains('\0')
            || custom.iter().any(|known| known.as_ref() == name)
        {
            return Err(Error::Wire("invalid accessibility action name"));
        }
        custom.push(std::sync::Arc::from(name));
    }
    Ok(Command::AccessibilityActions(
        id,
        AccessibilityActions { standard, custom },
    ))
}
pub(super) fn announce<'a>(payload: &mut Reader<'a>) -> Result<Command<'a>> {
    let id = payload.u32()?;
    let priority = payload.u8()?;
    let len = payload.u32()? as usize;
    let text = std::str::from_utf8(payload.take(len)?).map_err(|_| Error::Wire("invalid UTF-8"))?;
    if priority > 1 || len > 4096 || text.trim().is_empty() || text.contains('\0') {
        return Err(Error::Wire("invalid announcement"));
    }
    Ok(Command::Announce(id, priority == 1, text))
}
