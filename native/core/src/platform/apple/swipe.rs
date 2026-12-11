//! Geometry of the row swipe-action panel, shared by the UIKit and AppKit
//! adapters. Each adapter keeps its own pan target and button construction.
use super::kit::PlatformPanRecognizer as Pan;
use super::kit::PlatformView;
use super::kit::{PlatformGestureRecognizer as Recognizer, PlatformGestureState as State};
use crate::gestures::{self as g, SwipeAction, SwipeActions};
use objc2::rc::Retained;
use objc2_core_foundation::{CGFloat, CGPoint, CGRect, CGSize};
use std::{
    cell::{Cell, RefCell},
    sync::Arc,
};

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

/// State of one row's swipe target; `panel` is the revealed action panel.
pub(crate) struct SwipeIvars {
    pub(crate) id: Cell<u32>,
    pub(crate) actions: RefCell<Arc<SwipeActions>>,
    pub(crate) offset: Cell<f64>,
    pub(crate) start: Cell<f64>,
    pub(crate) panel: RefCell<Option<Retained<PlatformView>>>,
}

impl SwipeIvars {
    pub(crate) fn new(id: u32, actions: &Arc<SwipeActions>) -> Self {
        Self {
            id: Cell::new(id),
            actions: RefCell::new(actions.clone()),
            offset: Cell::new(0.),
            start: Cell::new(0.),
            panel: RefCell::new(None),
        }
    }
}

/// Tracks a horizontal pan on the row: `apply` follows the finger, `settle` runs
/// once on release with the resting offset, then the chosen action is reported.
pub(crate) fn pan(
    ivars: &SwipeIvars,
    recognizer: &Pan,
    apply: impl Fn(&PlatformView, CGFloat),
    settle: impl Fn(&PlatformView, CGFloat),
) {
    let Some(view) = recognizer.view() else {
        return;
    };
    let state = recognizer.state();
    let width = view.bounds().size.width;
    let (leading, trailing) = extents(&ivars.actions.borrow());
    if state == State::Began {
        ivars.start.set(ivars.offset.get());
    }
    let dx = recognizer.translationInView(Some(&view)).x;
    let offset = g::clamp_swipe(ivars.start.get() + dx, width, leading, trailing);
    if state == State::Began || state == State::Changed {
        apply(&view, offset);
    } else if state == State::Ended || state == State::Cancelled {
        let velocity = recognizer.velocityInView(Some(&view)).x;
        let actions = ivars.actions.borrow().clone();
        let (target, invoke) = if state == State::Ended {
            g::settle_swipe(offset, velocity, width, leading, trailing, &actions)
        } else {
            (0., None)
        };
        settle(&view, target);
        if let Some(value) = invoke {
            emit_action(ivars.id.get(), value as f32);
        }
    }
}

pub(crate) fn emit_action(id: u32, value: f32) {
    crate::events::emit(id, g::EVENT_ACTION, value, String::new());
}

/// Whether a recognizer of the row may begin: the tap-to-close recognizer only
/// while the row is open, the pan only for a mostly horizontal drag toward a side
/// that has actions (or any such drag while open).
pub(crate) fn may_begin(ivars: &SwipeIvars, recognizer: &Recognizer) -> bool {
    let open = ivars.offset.get() != 0.;
    recognizer.downcast_ref::<Pan>().map_or(open, |pan| {
        let v = pan.velocityInView(pan.view().as_deref());
        let (leading, trailing) = extents(&ivars.actions.borrow());
        v.x.abs() > v.y.abs() && (open || (v.x > 0. && leading > 0.) || (v.x < 0. && trailing > 0.))
    })
}
