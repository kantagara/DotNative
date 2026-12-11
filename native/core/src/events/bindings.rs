//! Physical-to-logical control ID bindings and in-flight interaction state.
use std::{cell::RefCell, collections::HashMap};
// Native callbacks may keep a physical control ID while its logical item changes.
// Resolve at enqueue time: already queued events keep their old logical ID.
#[derive(Default)]
pub(super) struct Bindings {
    pub(super) physical: HashMap<u32, u32>,
    pub(super) logical: HashMap<u32, u32>,
    pub(super) interacting: HashMap<u32, u8>,
}
thread_local! { pub(super) static BINDINGS: RefCell<Bindings> = RefCell::new(Bindings::default()); }
#[cfg(any(test, not(target_os = "windows")))]
pub(crate) fn rebind(old: u32, new: u32) {
    BINDINGS.with(|b| {
        let mut b = b.borrow_mut();
        let physical = b.logical.remove(&old).unwrap_or(old);
        b.physical.insert(physical, new);
        b.logical.insert(new, physical);
        b.interacting.remove(&old);
    });
}
#[cfg(any(test, not(target_os = "windows")))]
pub(crate) fn is_interacting(id: u32) -> bool {
    BINDINGS.with(|b| b.borrow().interacting.get(&id).copied().unwrap_or(0) != 0)
}
pub(crate) fn retain_bindings(live: impl Fn(u32) -> bool) {
    BINDINGS.with(|b| {
        let mut b = b.borrow_mut();
        b.physical.retain(|_, id| live(*id));
        b.logical.retain(|id, _| live(*id));
        b.interacting.retain(|id, _| live(*id));
    });
}
