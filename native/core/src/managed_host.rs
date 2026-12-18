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
    /// Version 3. Drains the dispatcher, plugin replies and native events
    /// without advancing the animation frame. Desktop loops call it for input
    /// wake-ups between display frames. `None` when a version 2 host registered.
    pump: Option<unsafe extern "C" fn() -> i32>,
}

/// The version 2 table: `Callbacks` without its trailing `pump` field.
const V2_SIZE: usize = std::mem::size_of::<Callbacks>() - std::mem::size_of::<usize>();

static CALLBACKS: OnceLock<Callbacks> = OnceLock::new();

/// Layout version of `Callbacks` (`DOTNATIVE_MANAGED_HOST_VERSION` in the C
/// header). Independent of the wire `PROTOCOL_VERSION`; version 2 adds the
/// window-insets callback, version 3 the frame-less `pump` callback. A version
/// 2 table is still accepted: it is a prefix of version 3.
pub(crate) const MANAGED_HOST_VERSION: u32 = 3;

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
    let expected = match version {
        2 => V2_SIZE,
        MANAGED_HOST_VERSION => std::mem::size_of::<Callbacks>(),
        _ => return -1,
    };
    if size != expected || callbacks.is_null() {
        return -1;
    }
    let mut table = Callbacks {
        start: None,
        resize: None,
        tick: None,
        stop: None,
        activity: None,
        theme: None,
        accessibility: None,
        insets: None,
        pump: None,
    };
    // SAFETY: `callbacks` is non-null (checked above) and, per this export's contract, points to
    //         `size` readable bytes holding the table of `version`; `size` was checked to be that
    //         version's size, which is at most `size_of::<Callbacks>()`. `Callbacks` is `repr(C)`
    //         and made only of nullable function pointers, so any prefix is a valid partial copy.
    unsafe {
        std::ptr::copy_nonoverlapping(callbacks.cast::<u8>(), (&raw mut table).cast::<u8>(), size);
    }
    let callbacks = table;
    if callbacks.start.is_none()
        || callbacks.resize.is_none()
        || callbacks.tick.is_none()
        || callbacks.stop.is_none()
        || callbacks.activity.is_none()
        || callbacks.theme.is_none()
        || callbacks.accessibility.is_none()
        || callbacks.insets.is_none()
        || (version >= 3 && callbacks.pump.is_none())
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

/// Input/async pump between display frames. A version 2 host has no separate
/// callback, so its tick runs instead.
#[cfg(all(feature = "desktop", any(target_os = "linux", target_os = "windows")))]
pub(crate) fn pump() -> i32 {
    // SAFETY: Registration stores the table only when `tick` is `Some`, so the unwrap holds; both
    //         targets stay alive for the process lifetime per the registration contract.
    CALLBACKS.get().map_or(-1, |c| unsafe {
        (c.pump.unwrap_or_else(|| c.tick.unwrap()))()
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    unsafe extern "C" fn size(_: f32, _: f32) -> i32 {
        0
    }
    unsafe extern "C" fn unit() -> i32 {
        0
    }
    unsafe extern "C" fn flag(_: i32) -> i32 {
        0
    }
    unsafe extern "C" fn accessibility(_: i32, _: f32, _: i32) -> i32 {
        0
    }
    unsafe extern "C" fn insets(_: f32, _: f32, _: f32) -> i32 {
        0
    }

    #[test]
    fn rejects_wrong_layouts_and_incomplete_tables() {
        let mut table = Callbacks {
            start: Some(size),
            resize: Some(size),
            tick: Some(unit),
            stop: Some(unit),
            activity: Some(flag),
            theme: Some(flag),
            accessibility: Some(accessibility),
            insets: Some(insets),
            pump: None,
        };
        let full = std::mem::size_of::<Callbacks>();
        // SAFETY: `table` is a live, aligned `Callbacks`; every size passed is at most its size.
        unsafe {
            assert_eq!(dotnative_register_managed_host(1, full, &table), -1);
            assert_eq!(dotnative_register_managed_host(2, full, &table), -1);
            assert_eq!(dotnative_register_managed_host(3, V2_SIZE, &table), -1);
            assert_eq!(
                dotnative_register_managed_host(3, full, std::ptr::null()),
                -1
            );
            // Version 3 requires the pump callback.
            assert_eq!(dotnative_register_managed_host(3, full, &table), -1);
            table.tick = None;
            assert_eq!(dotnative_register_managed_host(2, V2_SIZE, &table), -1);
        }
    }
}
