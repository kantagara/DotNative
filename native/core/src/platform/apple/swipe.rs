//! Geometry of the row swipe-action panel, shared by the UIKit and AppKit
//! adapters. Each adapter keeps its own pan target and button construction.
use super::kit::PlatformView;
use crate::gestures::{self as g, SwipeAction, SwipeActions};
use objc2_core_foundation::{CGFloat, CGPoint, CGRect, CGSize};

/// Total width of the leading and trailing action lists.
pub(crate) fn extents(actions: &SwipeActions) -> (f64, f64) {
    let extent = |list: &[SwipeAction]| {
        list.iter()
            .map(|a| g::action_width(a.title.chars().count()))
            .sum::<f64>()
    };
    (extent(&actions.leading), extent(&actions.trailing))
}

/// Puts `panel` in the strip that `offset` uncovers and divides the strip among
/// the buttons of the revealed list. `tag_of` returns a subview's action tag, or
/// `None` for a subview that is not an action button (it is hidden).
pub(crate) fn place_panel(
    actions: &SwipeActions,
    panel: &PlatformView,
    offset: CGFloat,
    (width, height): (CGFloat, CGFloat),
    tag_of: impl Fn(&PlatformView) -> Option<isize>,
) {
    let (x, strip) = if offset < 0. {
        (width, -offset)
    } else {
        (-offset, offset)
    };
    panel.setHidden(offset == 0.);
    panel.setFrame(CGRect::new(CGPoint::new(x, 0.), CGSize::new(strip, height)));
    let (list, base) = if offset < 0. {
        (&actions.trailing, g::TRAILING)
    } else {
        (&actions.leading, 0)
    };
    let natural: f64 = list
        .iter()
        .map(|a| g::action_width(a.title.chars().count()))
        .sum::<f64>()
        .max(1.);
    let mut cursor = 0.;
    for subview in panel.subviews().iter() {
        let Some(tag) = tag_of(&subview).map(|tag| tag as u32) else {
            subview.setHidden(true);
            continue;
        };
        let index = tag.wrapping_sub(base) as usize;
        let Some(action) = list.get(index).filter(|_| tag >= base && tag < base + 16) else {
            subview.setHidden(true);
            continue;
        };
        let share = g::action_width(action.title.chars().count()) / natural * strip;
        subview.setHidden(false);
        subview.setFrame(CGRect::new(
            CGPoint::new(cursor, 0.),
            CGSize::new(share, height),
        ));
        cursor += share;
    }
}
