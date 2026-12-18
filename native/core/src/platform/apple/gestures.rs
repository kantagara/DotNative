//! Gesture-recognizer readings and the tap, long-press and pan events that the
//! UIKit and AppKit adapters report identically.
use super::kit::PlatformPanRecognizer as Pan;
use super::kit::{PlatformGestureRecognizer as Recognizer, PlatformGestureState as State};
use crate::gestures as g;
use objc2_core_foundation::CGPoint;

pub(crate) fn location(recognizer: &Recognizer) -> CGPoint {
    let view = recognizer.view();
    recognizer.locationInView(view.as_deref())
}

/// The protocol phase of a recognizer's state, or `None` while it is idle.
pub(crate) fn phase(recognizer: &Recognizer) -> Option<f32> {
    let state = recognizer.state();
    [
        (State::Began, g::BEGAN),
        (State::Changed, g::CHANGED),
        (State::Ended, g::ENDED),
        (State::Cancelled, g::CANCELLED),
    ]
    .into_iter()
    .find(|(s, _)| *s == state)
    .map(|(_, v)| v)
}

pub(crate) fn emit_tap(id: u32, recognizer: &Recognizer, count: u8) {
    if recognizer.state() == State::Ended {
        let p = location(recognizer);
        g::emit(id, g::EVENT_TAP, count as f32, &[p.x, p.y]);
    }
}

pub(crate) fn emit_long_press(id: u32, recognizer: &Recognizer) {
    // A moving long press reports Changed; only phases are meaningful.
    if let Some(phase) = phase(recognizer).filter(|p| *p != g::CHANGED) {
        let p = location(recognizer);
        g::emit(id, g::EVENT_LONG_PRESS, phase, &[p.x, p.y]);
    }
}

/// Reports a pan with its translation and velocity limited to `axis` (1 = x, 2 = y).
pub(crate) fn emit_pan(id: u32, axis: u8, recognizer: &Pan) {
    if let Some(phase) = phase(recognizer) {
        let view = recognizer.view();
        let t = recognizer.translationInView(view.as_deref());
        let v = recognizer.velocityInView(view.as_deref());
        let p = location(recognizer);
        let (t, v) = match axis {
            1 => (CGPoint::new(t.x, 0.), CGPoint::new(v.x, 0.)),
            2 => (CGPoint::new(0., t.y), CGPoint::new(0., v.y)),
            _ => (t, v),
        };
        g::emit(id, g::EVENT_PAN, phase, &[t.x, t.y, v.x, v.y, p.x, p.y]);
    }
}

/// Gesture arena: an axis-constrained pan only begins when the drag is dominant
/// on its axis, so an enclosing scroll view keeps the other axis.
pub(crate) fn pan_may_begin(axis: u8, pan: &Pan) -> bool {
    let view = pan.view();
    let velocity = pan.velocityInView(view.as_deref());
    // A drag delivered in one coalesced mouse event can have a translation
    // before the recognizer has a second sample for velocity.
    dominant(axis, velocity, || pan.translationInView(view.as_deref()))
}

fn dominant(axis: u8, velocity: CGPoint, translation: impl FnOnce() -> CGPoint) -> bool {
    let v = if velocity.x == 0. && velocity.y == 0. {
        translation()
    } else {
        velocity
    };
    match axis {
        1 => v.x.abs() > v.y.abs(),
        2 => v.y.abs() > v.x.abs(),
        _ => true,
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn coalesced_pan_uses_translation_only_without_velocity() {
        let zero = CGPoint::new(0., 0.);
        let across = CGPoint::new(-101., 2.);
        assert!(dominant(1, zero, || across));
        assert!(!dominant(2, zero, || across));
        assert!(!dominant(1, zero, || zero));
        assert!(dominant(2, CGPoint::new(0., 7.), || across));
    }
}
