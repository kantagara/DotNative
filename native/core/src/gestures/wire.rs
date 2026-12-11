//! Wire parsing of opcodes 60-62 (gestures, refresh, swipe actions).
use super::{Gestures, Refresh, SwipeAction, SwipeActions, SIMULTANEOUS, SWIPE};
use crate::{Error, Result};
use std::sync::Arc;

struct Bytes<'a> {
    bytes: &'a [u8],
    cursor: usize,
}
impl<'a> Bytes<'a> {
    fn take(&mut self, count: usize) -> Result<&'a [u8]> {
        let end = self
            .cursor
            .checked_add(count)
            .ok_or(Error::Wire("length overflow"))?;
        let value = self
            .bytes
            .get(self.cursor..end)
            .ok_or(Error::Wire("truncated field"))?;
        self.cursor = end;
        Ok(value)
    }
    fn u8(&mut self) -> Result<u8> {
        Ok(self.take(1)?[0])
    }
    fn u32(&mut self) -> Result<u32> {
        Ok(u32::from_le_bytes(self.take(4)?.try_into().unwrap()))
    }
    fn f32(&mut self) -> Result<f32> {
        Ok(f32::from_le_bytes(self.take(4)?.try_into().unwrap()))
    }
    fn rgba(&mut self) -> Result<[u8; 4]> {
        Ok(self.take(4)?.try_into().unwrap())
    }
    fn flag(&mut self, message: &'static str) -> Result<bool> {
        match self.u8()? {
            0 => Ok(false),
            1 => Ok(true),
            _ => Err(Error::Wire(message)),
        }
    }
}

/// Parsed payload of opcodes 60-62 (after the node ID).
pub(crate) enum Payload {
    Gestures(Gestures),
    Refresh(Refresh),
    SwipeActions(SwipeActions),
}

/// Parses a complete opcode 60/61/62 payload: u32 node ID followed by the body.
pub(crate) fn parse(opcode: u8, bytes: &[u8]) -> Result<(u32, Payload)> {
    let mut p = Bytes { bytes, cursor: 0 };
    let id = p.u32()?;
    if id == 0 {
        return Err(Error::Wire("zero node ID"));
    }
    let payload = match opcode {
        60 => {
            let gestures = Gestures {
                mask: p.u8()?,
                tap_count: p.u8()?,
                long_press: p.f32()?,
                pan_axis: p.u8()?,
                swipe: p.u8()?,
                flags: p.u8()?,
            };
            if gestures.mask > 63
                || !(1..=3).contains(&gestures.tap_count)
                || !gestures.long_press.is_finite()
                || !(0.1..=10.).contains(&gestures.long_press)
                || gestures.pan_axis > 2
                || gestures.swipe > 15
                || (gestures.swipe != 0) != gestures.has(SWIPE)
                || gestures.flags > SIMULTANEOUS
            {
                return Err(Error::Wire("invalid gesture configuration"));
            }
            Payload::Gestures(gestures)
        }
        61 => {
            let refresh = Refresh {
                enabled: p.flag("invalid refresh flag")?,
                refreshing: p.flag("invalid refresh flag")?,
                revision: p.u32()?,
            };
            if refresh.refreshing && !refresh.enabled {
                return Err(Error::Wire(
                    "refreshing requires an enabled refresh control",
                ));
            }
            Payload::Refresh(refresh)
        }
        62 => {
            let leading = p.u8()? as usize;
            let trailing = p.u8()? as usize;
            if leading > 3 || trailing > 3 {
                return Err(Error::Wire("at most three swipe actions per edge"));
            }
            let mut actions = Vec::with_capacity(leading + trailing);
            for _ in 0..leading + trailing {
                let destructive = p.flag("invalid swipe action flags")?;
                let background = p.rgba()?;
                let foreground = p.rgba()?;
                let length = p.u32()? as usize;
                if !(1..=128).contains(&length) {
                    return Err(Error::Wire("invalid swipe action title length"));
                }
                let title = std::str::from_utf8(p.take(length)?)
                    .map_err(|_| Error::Wire("invalid UTF-8"))?;
                if title.trim().is_empty() || title.contains('\0') {
                    return Err(Error::Wire("blank swipe action title"));
                }
                actions.push(SwipeAction {
                    title: Arc::from(title),
                    background,
                    foreground,
                    destructive,
                });
            }
            let trailing = actions.split_off(leading);
            Payload::SwipeActions(SwipeActions {
                leading: actions,
                trailing,
            })
        }
        _ => return Err(Error::Wire("unknown opcode")),
    };
    if p.cursor != bytes.len() {
        return Err(Error::Wire("trailing bytes"));
    }
    Ok((id, payload))
}
