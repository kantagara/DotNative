//! Entry point of an in-process Windows/Linux application. The managed
//! executable owns `main`: it registers its callbacks
//! (`dotnative_register_managed_host`), names its window
//! (`dotnative_desktop_configure`) and then calls `dotnative_runner_main`, which
//! runs the same Win32/WinUI or GTK loop as the preview on the calling thread.
//! No socket, port or token exists in this configuration.
#[path = "../../dev_host_support.rs"]
mod support;

use std::sync::Mutex;

pub(super) use support::diagnostic;

struct Window {
    title: Option<String>,
    size: Option<(f32, f32)>,
}

static WINDOW: Mutex<Window> = Mutex::new(Window {
    title: None,
    size: None,
});

fn window() -> std::sync::MutexGuard<'static, Window> {
    WINDOW
        .lock()
        .unwrap_or_else(|poisoned| poisoned.into_inner())
}

pub(super) fn title() -> Option<String> {
    window().title.clone()
}

pub(super) fn size() -> Option<(f32, f32)> {
    window().size
}

/// Names and sizes the application window. Call before `dotnative_runner_main`.
///
/// # Safety
/// `title` is null (with `title_len` 0) or points to `title_len` readable bytes
/// for the duration of this call.
#[no_mangle]
pub unsafe extern "C" fn dotnative_desktop_configure(
    title: *const u8,
    title_len: usize,
    width: f32,
    height: f32,
) -> i32 {
    if title_len > 1024
        || (title.is_null() && title_len != 0)
        || !width.is_finite()
        || !height.is_finite()
        || width < 0.
        || height < 0.
        || (width == 0.) != (height == 0.)
    {
        return -1;
    }
    let text = if title_len == 0 {
        None
    } else {
        // SAFETY: `title` is non-null here (a null pointer with a non-zero length was rejected
        //         above) and the caller guarantees `title_len` readable bytes for this call.
        let bytes = unsafe { std::slice::from_raw_parts(title, title_len) };
        match std::str::from_utf8(bytes) {
            Ok(text) => Some(text.to_owned()),
            Err(_) => return -1,
        }
    };
    let mut window = window();
    window.title = text;
    window.size = (width > 0.).then_some((width.clamp(200., 8192.), height.clamp(150., 8192.)));
    0
}

/// Runs the application on the calling thread until its window closes.
///
/// # Safety
/// Call once, on the process main thread, after `dotnative_register_managed_host`
/// succeeded. `argc`/`argv` are reserved and never read.
#[no_mangle]
pub unsafe extern "C" fn dotnative_runner_main(
    _argc: i32,
    _argv: *const *const std::ffi::c_char,
) -> i32 {
    // `panic = "abort"` ends the process after the hook; leave the reason where
    // a windowed application can find it (log file, debugger output).
    std::panic::set_hook(Box::new(|info| {
        diagnostic(&format!("DotNative application panicked: {info}"));
    }));
    super::run_preview(false);
    0
}
