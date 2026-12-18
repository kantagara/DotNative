use super::*;

/// NSButton runs a modal tracking loop inside mouseDown and returns after mouse-up.
/// Release any press still reported and resync hover the loop swallowed.
pub(super) fn finish_button_tracking(button: &NSButton, state: &MacInteractionState) {
    if let Some(cell) = button
        .cell()
        .and_then(|cell| cell.downcast::<NativeButtonCell>().ok())
    {
        cell.set_pressed(false);
    }
    reconcile_hover(button, state);
}
pub(super) fn update_tracking_area(view: &NSView, state: &MacInteractionState) {
    if let Some(old) = state.tracking.borrow_mut().take() {
        view.removeTrackingArea(&old);
    }
    use objc2_app_kit::{NSTrackingArea, NSTrackingAreaOptions as O};
    // A tracking area added while the cursor is already inside never reports
    // mouseExited unless it assumes inside. Re-rendering after a click recreates
    // areas under the cursor, which used to leave hover stuck on.
    let inside = reconcile_hover(view, state);
    let mut options = O::MouseEnteredAndExited | O::ActiveInKeyWindow | O::InVisibleRect;
    if inside {
        options |= O::AssumeInside;
    }
    // SAFETY: `NSTrackingArea::alloc()` returns an unretained allocation consumed by the
    //         initialiser; `view` is the live owner for the whole call and the options value is a
    //         valid NSTrackingAreaOptions mask. The area is retained by the view once added.
    let area = unsafe {
        NSTrackingArea::initWithRect_options_owner_userInfo(
            NSTrackingArea::alloc(),
            CGRect::ZERO,
            options,
            Some(view),
            None,
        )
    };
    view.addTrackingArea(&area);
    *state.tracking.borrow_mut() = Some(area);
}
pub(super) fn set_hovered(state: &MacInteractionState, value: bool) {
    if state.hovered.replace(value) != value {
        crate::events::emit(state.id, 8, if value { 1. } else { 0. }, String::new());
    }
}
/// Sync the reported hover state with the real cursor position; returns it.
pub(super) fn reconcile_hover(view: &NSView, state: &MacInteractionState) -> bool {
    let inside = view.window().is_some_and(|window| {
        if !window.isKeyWindow() || view.isHiddenOrHasHiddenAncestor() {
            return false;
        }
        let point = view.convertPoint_fromView(window.mouseLocationOutsideOfEventStream(), None);
        let visible = view.visibleRect();
        point.x >= visible.origin.x
            && point.y >= visible.origin.y
            && point.x < visible.origin.x + visible.size.width
            && point.y < visible.origin.y + visible.size.height
    });
    set_hovered(state, inside);
    inside
}
pub(super) struct MacInteractionState {
    pub(super) id: u32,
    pub(super) tracking: RefCell<Option<Retained<objc2_app_kit::NSTrackingArea>>>,
    pub(super) hovered: std::cell::Cell<bool>,
}
