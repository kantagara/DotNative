//! Gesture recognizers, pull-to-refresh and row swipe actions (opcodes 60-62,
//! events 40-46). Platform adapters install only the recognizers a node
//! subscribes to; this module owns the wire format and event text encoding.
// Desktop adapters (GTK/WinUI) and the headless engine do not present gestures.
#[cfg(any(test, target_vendor = "apple"))]
mod physics;
#[cfg(test)]
mod tests;
mod wire;

#[cfg(target_vendor = "apple")]
pub(crate) use physics::action_width;
#[cfg(any(test, target_os = "macos"))]
pub(crate) use physics::swipe_direction;
#[cfg(any(test, target_vendor = "apple"))]
pub(crate) use physics::{clamp_swipe, settle_swipe};
pub(crate) use wire::{parse, Payload};

use std::sync::Arc;

#[cfg(target_vendor = "apple")]
pub(crate) const TAP: u8 = 1;
#[cfg(target_vendor = "apple")]
pub(crate) const LONG_PRESS: u8 = 2;
#[cfg(target_vendor = "apple")]
pub(crate) const PAN: u8 = 4;
#[cfg(target_vendor = "apple")]
pub(crate) const PINCH: u8 = 8;
#[cfg(target_vendor = "apple")]
pub(crate) const ROTATION: u8 = 16;
pub(crate) const SWIPE: u8 = 32;
/// `flags` bit: the pan may run simultaneously with an enclosing scroll view.
pub(crate) const SIMULTANEOUS: u8 = 1;

/// Event kinds owned by this module.
#[cfg(target_vendor = "apple")]
pub(crate) use crate::events::kinds::{
    EVENT_ACTION, EVENT_LONG_PRESS, EVENT_PAN, EVENT_PINCH, EVENT_ROTATION, EVENT_SWIPE, EVENT_TAP,
};

/// Continuous gesture phases carried in the event value.
#[cfg(target_vendor = "apple")]
pub(crate) const BEGAN: f32 = 1.;
#[cfg(target_vendor = "apple")]
pub(crate) const CHANGED: f32 = crate::events::kinds::PHASE_CHANGED;
#[cfg(target_vendor = "apple")]
pub(crate) const ENDED: f32 = 3.;
#[cfg(target_vendor = "apple")]
pub(crate) const CANCELLED: f32 = 4.;
/// Event 46 value requesting a pull-to-refresh.
#[cfg(target_vendor = "apple")]
pub(crate) const REFRESH: f32 = -1.;
/// Event 46 value offset of trailing swipe actions (leading actions are 0..3).
#[cfg(any(test, target_vendor = "apple"))]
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

/// Event text: comma-separated invariant decimals.
#[cfg(any(test, target_vendor = "apple"))]
// Gesture values are f32 on the native side; finite f64 inputs round to the nearest f32.
#[allow(clippy::cast_possible_truncation)]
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
#[cfg(target_vendor = "apple")]
pub(crate) fn emit(id: u32, kind: u32, value: f32, values: &[f64]) {
    crate::events::emit(id, kind, value, text(values));
}
