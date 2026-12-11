//! Versioned in-process callback bridge for Mono/CoreCLR application hosts.
// Toolkit geometry and handle conversions (CGFloat, f32, i32, JNI jint); each value is produced by the adapter and validated before it reaches here, and invariants are documented where they are established.
#![allow(
    clippy::cast_possible_truncation,
    clippy::cast_possible_wrap,
    clippy::cast_sign_loss,
    clippy::unwrap_used
)]
use std::sync::OnceLock;

#[repr(C)]
#[derive(Clone, Copy)]
pub struct Callbacks {
    start: Option<unsafe extern "C" fn(f32, f32) -> i32>,
    resize: Option<unsafe extern "C" fn(f32, f32) -> i32>,
    tick: Option<unsafe extern "C" fn() -> i32>,
    stop: Option<unsafe extern "C" fn() -> i32>,
    activity: Option<unsafe extern "C" fn(i32) -> i32>,
    theme: Option<unsafe extern "C" fn(i32) -> i32>,
    accessibility: Option<unsafe extern "C" fn(i32, f32, i32) -> i32>,
    insets: Option<unsafe extern "C" fn(f32, f32, f32) -> i32>,
}

static CALLBACKS: OnceLock<Callbacks> = OnceLock::new();

/// Layout version of `Callbacks` (`DOTNATIVE_MANAGED_HOST_VERSION` in the C
/// header). Independent of the wire `PROTOCOL_VERSION`; version 2 adds the
/// window-insets callback.
pub(crate) const MANAGED_HOST_VERSION: u32 = 2;

/// Registers the managed host callbacks once per process.
///
/// # Safety
/// `callbacks` points to a readable `Callbacks` of `size` bytes for this call;
/// every callback target stays alive for the process lifetime.
#[no_mangle]
pub unsafe extern "C" fn dotnative_register_managed_host(
    version: u32,
    size: usize,
    callbacks: *const Callbacks,
) -> i32 {
    // Host and runtime ship together; any other layout is rejected.
    if version != MANAGED_HOST_VERSION
        || size != std::mem::size_of::<Callbacks>()
        || callbacks.is_null()
    {
        return -1;
    }
    // SAFETY: `callbacks` is non-null (checked above) and, per this export's contract, points to a
    //         readable, properly aligned `Callbacks` of exactly `size_of::<Callbacks>()` bytes (`size` was
    //         checked); `Callbacks` is `Copy`, so the read copies it out.
    let callbacks = unsafe { *callbacks };
    if callbacks.start.is_none()
        || callbacks.resize.is_none()
        || callbacks.tick.is_none()
        || callbacks.stop.is_none()
        || callbacks.activity.is_none()
        || callbacks.theme.is_none()
        || callbacks.accessibility.is_none()
        || callbacks.insets.is_none()
    {
        return -1;
    }
    CALLBACKS.set(callbacks).map_or(-1, |_| 0)
}

#[no_mangle]
pub extern "C" fn dotnative_app_start(width: f32, height: f32) -> i32 {
    CALLBACKS
        .get()
        // SAFETY: Registration stores callbacks only when every field is `Some`, so the unwrap holds; the
        //         target stays alive for the process lifetime per the registration contract.
        .map_or(-1, |c| unsafe { (c.start.unwrap())(width, height) })
}
#[no_mangle]
pub extern "C" fn dotnative_app_resize(width: f32, height: f32) -> i32 {
    CALLBACKS
        .get()
        // SAFETY: Registration stores callbacks only when every field is `Some`, so the unwrap holds; the
        //         target stays alive for the process lifetime per the registration contract.
        .map_or(-1, |c| unsafe { (c.resize.unwrap())(width, height) })
}
#[no_mangle]
pub extern "C" fn dotnative_app_insets(top: f32, bottom: f32, keyboard: f32) -> i32 {
    // SAFETY: Registration stores callbacks only when every field is `Some`, so the unwrap holds; the
    //         target stays alive for the process lifetime per the registration contract.
    CALLBACKS.get().map_or(-1, |c| unsafe {
        (c.insets.unwrap())(top, bottom, keyboard)
    })
}
#[no_mangle]
pub extern "C" fn dotnative_app_tick() -> i32 {
    CALLBACKS
        .get()
        // SAFETY: Registration stores callbacks only when every field is `Some`, so the unwrap holds; the
        //         target stays alive for the process lifetime per the registration contract.
        .map_or(-1, |c| unsafe { (c.tick.unwrap())() })
}
#[no_mangle]
pub extern "C" fn dotnative_app_stop() -> i32 {
    CALLBACKS
        .get()
        // SAFETY: Registration stores callbacks only when every field is `Some`, so the unwrap holds; the
        //         target stays alive for the process lifetime per the registration contract.
        .map_or(-1, |c| unsafe { (c.stop.unwrap())() })
}
#[no_mangle]
pub extern "C" fn dotnative_app_activity(activity: i32) -> i32 {
    CALLBACKS
        .get()
        // SAFETY: Registration stores callbacks only when every field is `Some`, so the unwrap holds; the
        //         target stays alive for the process lifetime per the registration contract.
        .map_or(-1, |c| unsafe { (c.activity.unwrap())(activity) })
}
#[no_mangle]
pub extern "C" fn dotnative_app_system_theme(theme: i32) -> i32 {
    CALLBACKS
        .get()
        // SAFETY: Registration stores callbacks only when every field is `Some`, so the unwrap holds; the
        //         target stays alive for the process lifetime per the registration contract.
        .map_or(-1, |c| unsafe { (c.theme.unwrap())(theme) })
}
#[no_mangle]
pub extern "C" fn dotnative_app_accessibility(motion: i32, scale: f32, contrast: i32) -> i32 {
    // SAFETY: Registration stores callbacks only when every field is `Some`, so the unwrap holds; the
    //         target stays alive for the process lifetime per the registration contract.
    CALLBACKS.get().map_or(-1, |c| unsafe {
        (c.accessibility.unwrap())(motion, scale, contrast)
    })
}
