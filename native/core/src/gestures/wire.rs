//! Wire parsing of opcodes 60-62 (gestures, refresh, swipe actions).
use super::{Gestures, Refresh, SwipeAction, SwipeActions, SIMULTANEOUS, SWIPE};
use crate::protocol::Reader;
use crate::{Error, Result};
use std::sync::Arc;

/// Parsed payload of opcodes 60-62 (after the node ID).
pub(crate) enum Payload {
    Gestures(Gestures),
    Refresh(Refresh),
    SwipeActions(SwipeActions),
}

/// Parses a complete opcode 60/61/62 payload: u32 node ID followed by the body.
pub(crate) fn parse(opcode: u8, bytes: &[u8]) -> Result<(u32, Payload)> {
    let mut p = Reader::new(bytes);
    let id = p.id()?;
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
            if gestures.mask > 127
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
    p.done()?;
    Ok((id, payload))
}
