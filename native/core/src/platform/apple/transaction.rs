//! Disables implicit Core Animation actions for the lifetime of the value.
use objc2_quartz_core::CATransaction;

// TODO(P13 follow-up): ios/sync.rs still declares its own copy of this guard. Once it
// imports this one instead, drop both `allow`s below.
#[cfg_attr(target_os = "ios", allow(dead_code))]
pub(crate) struct NoLayerAnimations;
#[cfg_attr(target_os = "ios", allow(dead_code))]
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
