//! Disables implicit Core Animation actions for the lifetime of the value.
//!
//! The flag is set on the current (normally the run loop's implicit)
//! transaction and put back afterwards; actions are looked up when a layer
//! property is set, so only the changes made in between are affected. No
//! transaction is begun or committed here: an explicit commit that is the
//! outermost one runs the toolkit's whole layout and display cycle inside the
//! flush, and the run loop then runs it a second time for the same frame.
use objc2_quartz_core::CATransaction;

pub(crate) struct NoLayerAnimations {
    previous: bool,
}
impl NoLayerAnimations {
    pub(crate) fn new() -> Self {
        let previous = CATransaction::disableActions();
        CATransaction::setDisableActions(true);
        Self { previous }
    }
}
impl Drop for NoLayerAnimations {
    fn drop(&mut self) {
        CATransaction::setDisableActions(self.previous);
    }
}
