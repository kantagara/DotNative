//! The application lifecycle the desktop loops drive. A preview build forwards
//! it to the development transport (a separate managed process over loopback
//! TCP); an in-process build forwards it to the managed callbacks registered by
//! the application executable. The loops in `windows.rs` and `linux` call only
//! this module, so they are identical for both.
#[cfg(feature = "dev-host")]
pub(super) use crate::dev_host::{
    dotnative_app_accessibility as accessibility, dotnative_app_activity as activity,
    dotnative_app_resize as resize, dotnative_app_start as start, dotnative_app_stop as stop,
    dotnative_app_system_theme as system_theme, tick,
};
#[cfg(feature = "managed-host")]
pub(super) use crate::managed_host::{
    dotnative_app_accessibility as accessibility, dotnative_app_activity as activity,
    dotnative_app_resize as resize, dotnative_app_start as start, dotnative_app_stop as stop,
    dotnative_app_system_theme as system_theme,
};

/// One UI-thread turn. `emit_frame` is true for a display frame, which also
/// advances animations; false for input and timer wake-ups between frames.
#[cfg(feature = "managed-host")]
pub(super) fn tick(emit_frame: bool) -> i32 {
    if emit_frame {
        crate::managed_host::dotnative_app_tick()
    } else {
        crate::managed_host::pump()
    }
}
