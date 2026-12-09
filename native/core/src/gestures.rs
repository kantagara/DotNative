//! Gesture recognizers, pull-to-refresh and row swipe actions (opcodes 60-62,
//! events 40-46). Platform adapters install only the recognizers a node
//! subscribes to; this module owns the wire format and event text encoding.
// Desktop adapters (GTK/WinUI) and the headless engine do not present gestures.
#![allow(dead_code)]
use crate::{Error, Result};
use std::sync::Arc;

pub(crate) const TAP: u8 = 1;
pub(crate) const LONG_PRESS: u8 = 2;
pub(crate) const PAN: u8 = 4;
pub(crate) const PINCH: u8 = 8;
pub(crate) const ROTATION: u8 = 16;
pub(crate) const SWIPE: u8 = 32;
/// `flags` bit: the pan may run simultaneously with an enclosing scroll view.
pub(crate) const SIMULTANEOUS: u8 = 1;

/// Event kinds owned by this module.
pub(crate) const EVENT_TAP: u32 = 40;
pub(crate) const EVENT_LONG_PRESS: u32 = 41;
pub(crate) const EVENT_PAN: u32 = 42;
pub(crate) const EVENT_PINCH: u32 = 43;
pub(crate) const EVENT_ROTATION: u32 = 44;
pub(crate) const EVENT_SWIPE: u32 = 45;
pub(crate) const EVENT_ACTION: u32 = 46;

/// Continuous gesture phases carried in the event value.
pub(crate) const BEGAN: f32 = 1.;
pub(crate) const CHANGED: f32 = 2.;
pub(crate) const ENDED: f32 = 3.;
pub(crate) const CANCELLED: f32 = 4.;
/// Event 46 value requesting a pull-to-refresh.
pub(crate) const REFRESH: f32 = -1.;
/// Event 46 value offset of trailing swipe actions (leading actions are 0..3).
pub(crate) const TRAILING: u32 = 16;

#[derive(Clone, Copy, Debug, PartialEq)]
pub struct Gestures {
    /// Bit set of TAP, LONG_PRESS, PAN, PINCH, ROTATION and SWIPE. Zero removes all.
    pub mask: u8,
    /// Taps required for the tap recognizer, 1..=3.
    pub tap_count: u8,
    /// Minimum long-press duration in seconds, 0.1..=10.
    pub long_press: f32,
    /// 0 free, 1 horizontal, 2 vertical.
    pub pan_axis: u8,
    /// Swipe direction bits: 1 right, 2 left, 4 up, 8 down.
    pub swipe: u8,
    /// SIMULTANEOUS.
    pub flags: u8,
}
impl Default for Gestures {
    fn default() -> Self {
        Self {
            mask: 0,
            tap_count: 1,
            long_press: 0.5,
            pan_axis: 0,
            swipe: 0,
            flags: 0,
        }
    }
}
impl Gestures {
    pub fn has(&self, bit: u8) -> bool {
        self.mask & bit != 0
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Default)]
pub struct Refresh {
    pub enabled: bool,
    /// Managed refresh task is running; false ends a native refresh.
    pub refreshing: bool,
    /// Bumped by the writer whenever a refresh completes, so an end request is
    /// always delivered even when the managed state never observed `refreshing`.
    pub revision: u32,
}

#[derive(Clone, Debug, PartialEq)]
pub struct SwipeAction {
    pub title: Arc<str>,
    pub background: [u8; 4],
    pub foreground: [u8; 4],
    /// A full swipe invokes the first destructive action on that edge.
    pub destructive: bool,
}
#[derive(Clone, Debug, PartialEq, Default)]
pub struct SwipeActions {
    pub leading: Vec<SwipeAction>,
    pub trailing: Vec<SwipeAction>,
}
impl SwipeActions {
    pub fn is_empty(&self) -> bool {
        self.leading.is_empty() && self.trailing.is_empty()
    }
}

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

/// True for continuous "changed" reports that may replace an older queued one.
pub(crate) fn coalesces(kind: u32, value: f32) -> bool {
    matches!(kind, EVENT_PAN | EVENT_PINCH | EVENT_ROTATION) && value == CHANGED
}

/// Discrete gestures and began/ended/cancelled phases are never shed.
pub(crate) fn retained(kind: u32, value: f32) -> bool {
    match kind {
        EVENT_TAP | EVENT_LONG_PRESS | EVENT_SWIPE | EVENT_ACTION => true,
        EVENT_PAN | EVENT_PINCH | EVENT_ROTATION => value != CHANGED,
        _ => false,
    }
}

/// Event text: comma-separated invariant decimals.
pub(crate) fn text(values: &[f64]) -> String {
    let mut out = String::with_capacity(values.len() * 8);
    for (index, value) in values.iter().enumerate() {
        if index != 0 {
            out.push(',');
        }
        let value = if value.is_finite() { *value as f32 } else { 0. };
        // Normalise negative zero so tests and parsers see "0".
        let value = if value == 0. { 0. } else { value };
        out.push_str(&value.to_string());
    }
    out
}

/// Emits a gesture event for a node. Values are logical units.
pub(crate) fn emit(id: u32, kind: u32, value: f32, values: &[f64]) {
    crate::events::emit(id, kind, value, text(values));
}

/// Swipe classification shared by adapters without a native swipe recognizer:
/// returns the direction bit for a released drag, or 0.
pub(crate) fn swipe_direction(dx: f64, dy: f64, vx: f64, vy: f64, allowed: u8) -> u8 {
    const MIN_DISTANCE: f64 = 24.;
    const MIN_VELOCITY: f64 = 300.;
    let direction = if dx.abs() >= dy.abs() {
        if dx.abs() < MIN_DISTANCE || vx.abs() < MIN_VELOCITY || dx.signum() != vx.signum() {
            0
        } else if dx > 0. {
            1
        } else {
            2
        }
    } else if dy.abs() < MIN_DISTANCE || vy.abs() < MIN_VELOCITY || dy.signum() != vy.signum() {
        0
    } else if dy < 0. {
        4
    } else {
        8
    };
    direction & allowed
}

/// Where a released swipe-action drag settles: the open offset (negative for
/// trailing) or 0, and whether a full swipe invokes the first destructive
/// action on that edge (event value).
pub(crate) fn settle_swipe(
    offset: f64,
    velocity: f64,
    width: f64,
    leading_extent: f64,
    trailing_extent: f64,
    actions: &SwipeActions,
) -> (f64, Option<u32>) {
    if offset > 0. && leading_extent > 0. {
        if actions.leading.first().is_some_and(|a| a.destructive) && offset > width * 0.6 {
            return (0., Some(0));
        }
        let open = offset > leading_extent / 2. || velocity > 500.;
        return (
            if open && velocity > -500. {
                leading_extent
            } else {
                0.
            },
            None,
        );
    }
    if offset < 0. && trailing_extent > 0. {
        if actions.trailing.first().is_some_and(|a| a.destructive) && -offset > width * 0.6 {
            return (0., Some(TRAILING));
        }
        let open = -offset > trailing_extent / 2. || velocity < -500.;
        return (
            if open && velocity < 500. {
                -trailing_extent
            } else {
                0.
            },
            None,
        );
    }
    (0., None)
}

/// Clamps a live swipe-action drag with rubber-banding past the action extent.
pub(crate) fn clamp_swipe(
    offset: f64,
    width: f64,
    leading_extent: f64,
    trailing_extent: f64,
) -> f64 {
    let band = |over: f64| over / (1. + over / width.max(1.)) * 0.5;
    if offset > 0. {
        if leading_extent <= 0. {
            0.
        } else if offset > leading_extent {
            leading_extent + band(offset - leading_extent)
        } else {
            offset
        }
    } else if trailing_extent <= 0. {
        0.
    } else if -offset > trailing_extent {
        -(trailing_extent + band(-offset - trailing_extent))
    } else {
        offset
    }
}

/// Logical width of one swipe action button for a title of `chars` characters.
pub(crate) fn action_width(chars: usize) -> f64 {
    (chars as f64 * 8. + 32.).clamp(72., 160.)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn record(opcode: u8, body: &[u8]) -> Vec<u8> {
        let mut out = 7u32.to_le_bytes().to_vec();
        out.extend_from_slice(body);
        let _ = opcode;
        out
    }

    fn gestures(mask: u8, taps: u8, press: f32, axis: u8, swipe: u8, flags: u8) -> Vec<u8> {
        let mut body = vec![mask, taps];
        body.extend_from_slice(&press.to_le_bytes());
        body.extend_from_slice(&[axis, swipe, flags]);
        record(60, &body)
    }

    #[test]
    fn gesture_payload_validation() {
        let Ok((7, Payload::Gestures(g))) = parse(60, &gestures(63, 2, 0.8, 1, 3, 1)) else {
            panic!("valid gestures rejected");
        };
        assert_eq!(
            (g.mask, g.tap_count, g.pan_axis, g.swipe, g.flags),
            (63, 2, 1, 3, 1)
        );
        assert!(parse(60, &gestures(0, 1, 0.5, 0, 0, 0)).is_ok());
        for bad in [
            gestures(64, 1, 0.5, 0, 0, 0),
            gestures(1, 0, 0.5, 0, 0, 0),
            gestures(1, 4, 0.5, 0, 0, 0),
            gestures(2, 1, 0.05, 0, 0, 0),
            gestures(2, 1, f32::NAN, 0, 0, 0),
            gestures(4, 1, 0.5, 3, 0, 0),
            gestures(32, 1, 0.5, 0, 0, 0),
            gestures(1, 1, 0.5, 0, 1, 0),
            gestures(32, 1, 0.5, 0, 16, 0),
            gestures(4, 1, 0.5, 0, 0, 2),
        ] {
            assert!(parse(60, &bad).is_err());
        }
        let mut long = gestures(1, 1, 0.5, 0, 0, 0);
        long.push(0);
        assert!(parse(60, &long).is_err());
        assert!(parse(60, &long[..long.len() - 2]).is_err());
        assert!(parse(60, &[0, 0, 0, 0, 1, 1, 0, 0, 0, 63, 0, 0, 0]).is_err());
    }

    #[test]
    fn refresh_and_swipe_payload_validation() {
        let refresh = |enabled: u8, refreshing: u8| {
            let mut body = vec![enabled, refreshing];
            body.extend_from_slice(&9u32.to_le_bytes());
            record(61, &body)
        };
        assert!(matches!(
            parse(61, &refresh(1, 1)),
            Ok((
                _,
                Payload::Refresh(Refresh {
                    enabled: true,
                    refreshing: true,
                    revision: 9
                })
            ))
        ));
        assert!(parse(61, &refresh(0, 1)).is_err());
        assert!(parse(61, &refresh(2, 0)).is_err());

        let action = |destructive: u8, title: &str| {
            let mut out = vec![destructive, 255, 0, 0, 255, 255, 255, 255, 255];
            out.extend_from_slice(&(title.len() as u32).to_le_bytes());
            out.extend_from_slice(title.as_bytes());
            out
        };
        let mut body = vec![1, 2];
        body.extend(action(0, "Pin"));
        body.extend(action(1, "Delete"));
        body.extend(action(0, "Flag"));
        let Ok((_, Payload::SwipeActions(actions))) = parse(62, &record(62, &body)) else {
            panic!("valid swipe actions rejected");
        };
        assert_eq!(actions.leading.len(), 1);
        assert_eq!(&*actions.trailing[0].title, "Delete");
        assert!(actions.trailing[0].destructive);
        assert!(parse(62, &record(62, &[0, 0])).is_ok());
        assert!(parse(62, &record(62, &[4, 0])).is_err());
        for bad in [action(2, "x"), action(0, " "), action(0, "")] {
            let mut body = vec![0, 1];
            body.extend(bad);
            assert!(parse(62, &record(62, &body)).is_err());
        }
        let mut invalid = vec![0, 1];
        invalid.extend(action(0, "ab"));
        let last = invalid.len() - 1;
        invalid[last] = 0xff;
        assert!(parse(62, &record(62, &invalid)).is_err());
    }

    #[test]
    fn swipe_classification_and_settling() {
        assert_eq!(swipe_direction(80., 5., 900., 10., 15), 1);
        assert_eq!(swipe_direction(-80., 5., -900., 10., 15), 2);
        assert_eq!(swipe_direction(3., -90., 0., -900., 15), 4);
        assert_eq!(swipe_direction(3., 90., 0., 900., 4), 0);
        assert_eq!(swipe_direction(80., 5., 100., 0., 15), 0);
        let actions = SwipeActions {
            leading: vec![],
            trailing: vec![SwipeAction {
                title: Arc::from("Delete"),
                background: [255, 0, 0, 255],
                foreground: [255; 4],
                destructive: true,
            }],
        };
        assert_eq!(
            settle_swipe(-50., 0., 300., 0., 80., &actions),
            (-80., None)
        );
        assert_eq!(settle_swipe(-30., 0., 300., 0., 80., &actions), (0., None));
        assert_eq!(
            settle_swipe(-250., 0., 300., 0., 80., &actions),
            (0., Some(TRAILING))
        );
        assert_eq!(settle_swipe(40., 0., 300., 0., 80., &actions), (0., None));
        assert_eq!(clamp_swipe(30., 300., 0., 80.), 0.);
        assert!(clamp_swipe(-200., 300., 0., 80.) > -200.);
        assert_eq!(text(&[1.5, -0., 2.]), "1.5,0,2");
    }
}
