//! DotNative: binary commands, Flexbox layout and native platform presentation.
// Rust 1.94's Android TLS macro emits an internal initializer that triggers this
// lint even though our thread_local declarations already use const initializers.
#![cfg_attr(target_os = "android", allow(clippy::missing_const_for_thread_local))]
#[cfg(all(feature = "dev-host", feature = "managed-host"))]
compile_error!("Use either dev-host or managed-host, not both.");
mod accessibility;
pub mod app_assets;
#[cfg(any(test, not(target_os = "android")))]
mod box_geometry;
#[cfg(feature = "dev-host")]
mod dev_host;
pub mod diagnostics;
mod engine;
mod events;
mod gestures;
mod gradients;
mod image_fit;
mod locale;
#[cfg(feature = "managed-host")]
mod managed_host;
pub mod native_controls;
mod platform_view;
mod plugins;
pub use events::dotnative_poll_click;
pub mod platform;
mod protocol;
pub use engine::{Engine, Frame, Measure, Node, RequireNativeMeasure};
pub use protocol::{Kind, LayoutStyle, Style};
use std::{cell::RefCell, sync::OnceLock, thread::ThreadId};
pub use taffy::{AvailableSpace, Size};

#[derive(Debug)]
pub enum Error {
    Wire(&'static str),
    Tree(&'static str),
    Measurement(&'static str),
    Layout(taffy::TaffyError),
}
pub type Result<T> = std::result::Result<T, Error>;
impl From<taffy::TaffyError> for Error {
    fn from(e: taffy::TaffyError) -> Self {
        Self::Layout(e)
    }
}
impl std::fmt::Display for Error {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(f, "{self:?}")
    }
}
impl std::error::Error for Error {}
static OWNER: OnceLock<ThreadId> = OnceLock::new();
thread_local! { static ENGINE: RefCell<Option<Engine>> = const { RefCell::new(None) }; }

/// Runner calls this once on the OS main thread, before the first C# flush.
/// On iOS use platform::ios::initialize to install both measurer and registry.
pub fn initialize(measure: Box<dyn Measure>) -> Result<()> {
    diagnostics::install_panic_hook();
    bind_thread()?;
    ENGINE.with(|slot| {
        let mut slot = slot
            .try_borrow_mut()
            .map_err(|_| Error::Tree("reentrant engine access"))?;
        if slot.is_some() {
            return Err(Error::Tree("session already initialized"));
        }
        *slot = Some(Engine::new(measure));
        Ok(())
    })
}
fn bind_thread() -> Result<()> {
    #[cfg(any(target_os = "ios", target_os = "macos"))]
    if objc2::MainThreadMarker::new().is_none() {
        return Err(Error::Tree("UIKit requires the OS main thread"));
    }
    // Unit tests run on many harness threads, each with its own thread-local
    // ENGINE; the process-wide owner only guards real hosts.
    if cfg!(test) {
        return Ok(());
    }
    let current = std::thread::current().id();
    if *OWNER.get_or_init(|| current) != current {
        return Err(Error::Tree("engine accessed from another thread"));
    }
    Ok(())
}
thread_local! {
    static COMMITTED: std::cell::Cell<bool> = const { std::cell::Cell::new(false) };
    static LAST_ERROR: RefCell<String> = const { RefCell::new(String::new()) };
}
/// Called by the engine when a batch replaces the committed model. Errors raised
/// before this point leave engine and native views exactly as they were.
pub(crate) fn mark_committed() {
    COMMITTED.with(|c| c.set(true));
}

/// `dotnative_flush` status: batch validated, committed and presented.
pub const FLUSH_OK: i32 = 0;
/// The batch was rejected before commit; engine and native views are unchanged.
pub const FLUSH_REJECTED: i32 = 1;
/// Failure after commit (presentation) or a panic; the session must be recreated.
pub const FLUSH_FATAL: i32 = 2;

unsafe fn flush_inner(buffer: *const u8, len: usize) -> i32 {
    diagnostics::install_panic_hook();
    diagnostics::reset();
    COMMITTED.with(|c| c.set(false));
    let outcome = std::panic::catch_unwind(|| -> Result<()> {
        if buffer.is_null() || !(16..=protocol::MAX_BYTES).contains(&len) {
            return Err(Error::Wire("invalid buffer pointer or length"));
        }
        bind_thread()?;
        // SAFETY: caller guarantees validity; non-null and bounded length checked.
        let bytes = unsafe { std::slice::from_raw_parts(buffer, len) };
        #[cfg(target_os = "ios")]
        {
            platform::ios::flush(bytes)
        }
        #[cfg(target_os = "macos")]
        {
            platform::macos::flush(bytes)
        }
        #[cfg(target_os = "android")]
        {
            platform::android::flush(bytes)
        }
        #[cfg(all(feature = "desktop", any(target_os = "linux", target_os = "windows")))]
        {
            platform::desktop::flush(bytes)
        }
        #[cfg(not(any(
            target_os = "ios",
            target_os = "macos",
            target_os = "android",
            all(feature = "desktop", any(target_os = "linux", target_os = "windows"))
        )))]
        ENGINE.with(|slot| {
            let mut slot = slot
                .try_borrow_mut()
                .map_err(|_| Error::Tree("reentrant flush"))?;
            slot.get_or_insert_with(|| Engine::new(Box::new(RequireNativeMeasure)))
                .flush(bytes)
        })
    });
    let context = diagnostics::context();
    let (status, message) = match outcome {
        Ok(Ok(())) => return FLUSH_OK,
        Ok(Err(error)) if !COMMITTED.with(|c| c.get()) => (
            FLUSH_REJECTED,
            format!("command batch rejected: {error}{context}"),
        ),
        Ok(Err(error)) => (
            FLUSH_FATAL,
            format!("presentation failed after commit: {error}{context}"),
        ),
        Err(panic) => {
            // The hook already captured location and context for this panic.
            let detail = diagnostics::take_panic()
                .unwrap_or_else(|| diagnostics::payload_message(panic.as_ref()).to_owned());
            (FLUSH_FATAL, format!("panic at FFI boundary: {detail}"))
        }
    };
    eprintln!("DotNative: {message}");
    LAST_ERROR.with(|e| *e.borrow_mut() = message);
    status
}

/// Synchronous C ABI returning a status instead of aborting: `FLUSH_OK`,
/// `FLUSH_REJECTED` (nothing changed) or `FLUSH_FATAL` (recreate the session).
/// Read the message with `dotnative_last_error`.
///
/// # Safety
/// `buffer` must point to `len` initialized, readable bytes in a single allocation,
/// stable and not mutated until this function returns. Called on the runner's OS
/// main thread. No pointer or borrowed text escapes this call.
#[no_mangle]
pub unsafe extern "C" fn dotnative_flush(buffer: *const u8, len: usize) -> i32 {
    unsafe { flush_inner(buffer, len) }
}

/// Copies the UTF-8 message of the last failed flush on this thread. Returns the
/// full message length; writes nothing when `capacity` is smaller than that.
///
/// # Safety
/// `buffer` points to `capacity` writable bytes, exclusively borrowed for this call.
#[no_mangle]
pub unsafe extern "C" fn dotnative_last_error(buffer: *mut u8, capacity: usize) -> usize {
    LAST_ERROR.with(|e| {
        let e = e.borrow();
        let length = e.len();
        if !buffer.is_null() && capacity >= length {
            // SAFETY: caller guarantees `capacity` writable bytes.
            unsafe { std::ptr::copy_nonoverlapping(e.as_ptr(), buffer, length) };
        }
        length
    })
}

/// Original v1 C ABI kept for existing runners: any failure aborts the process.
///
/// # Safety
/// Same contract as `dotnative_flush`.
#[no_mangle]
pub unsafe extern "C" fn flush_commands(buffer: *const u8, len: usize) {
    if unsafe { flush_inner(buffer, len) } != FLUSH_OK {
        std::process::abort();
    }
}

#[cfg(test)]
mod tests;

mod font_assets;
