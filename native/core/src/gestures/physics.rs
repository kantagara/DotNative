//! Swipe classification and swipe-action drag physics.
use super::{SwipeActions, TRAILING};

/// Swipe classification shared by adapters without a native swipe recognizer:
/// returns the direction bit for a released drag, or 0.
#[cfg(any(test, target_os = "macos"))]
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
#[cfg(target_vendor = "apple")]
pub(crate) fn action_width(chars: usize) -> f64 {
    (chars as f64 * 8. + 32.).clamp(72., 160.)
}
