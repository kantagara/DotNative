//! Disables implicit Core Animation actions for the lifetime of the value.
use objc2_quartz_core::CATransaction;

pub(crate) struct NoLayerAnimations;
impl NoLayerAnimations {
    pub(crate) fn new() -> Self {
        CATransaction::begin();
        CATransaction::setDisableActions(true);
        Self
    }
}
impl Drop for NoLayerAnimations {
    fn drop(&mut self) {
        CATransaction::commit();
    }
}
