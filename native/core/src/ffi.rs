//! The C ABI: shared checks for borrowing caller memory and copying results out,
//! and the flush exports with their status codes.

use crate::{bind_thread, diagnostics, platform, protocol, session, Error, Result};
use std::cell::RefCell;

/// Borrows `len` bytes at `ptr` for one call. `None` for a null pointer, a length
/// above `max` or above `isize::MAX`. A zero length yields an empty slice without
/// reading the pointer (it may be dangling).
///
/// # Safety
/// A non-null `ptr` with `len > 0` must be readable for `len` bytes for the
/// chosen lifetime `'a`, which must not outlive the call.
pub(crate) unsafe fn borrow_bytes<'a>(ptr: *const u8, len: usize, max: usize) -> Option<&'a [u8]> {
    if ptr.is_null() || len > max || len > isize::MAX as usize {
        return None;
    }
    if len == 0 {
        return Some(&[]);
    }
    // SAFETY: non-null, bounded length, readable per the caller's contract.
    Some(unsafe { std::slice::from_raw_parts(ptr, len) })
}

/// Copies `bytes` to `buffer` when `buffer` is non-null and `capacity` holds all
/// of them. Always returns the required length, so callers can size and retry.
///
/// # Safety
/// A non-null `buffer` must be writable for `capacity` bytes, exclusively
/// borrowed for this call.
pub(crate) unsafe fn write_out(buffer: *mut u8, capacity: usize, bytes: &[u8]) -> usize {
    if !buffer.is_null() && capacity >= bytes.len() && !bytes.is_empty() {
        // SAFETY: `capacity >= bytes.len()` writable bytes; `bytes` is a distinct borrow.
        unsafe { std::ptr::copy_nonoverlapping(bytes.as_ptr(), buffer, bytes.len()) };
    }
    bytes.len()
}

thread_local! {
    static LAST_ERROR: RefCell<String> = const { RefCell::new(String::new()) };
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
    session::reset_committed();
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
        crate::session::ENGINE.with(|slot| {
            let mut slot = slot
                .try_borrow_mut()
                .map_err(|_| Error::Tree("reentrant flush"))?;
            slot.get_or_insert_with(|| crate::Engine::new(Box::new(crate::RequireNativeMeasure)))
                .flush(bytes)
        })
    });
    let context = diagnostics::context();
    let (status, message) = match outcome {
        Ok(Ok(())) => return FLUSH_OK,
        Ok(Err(error)) if !session::is_committed() => (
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
    // SAFETY: `dotnative_flush` is itself `unsafe extern "C"`; its documented contract (readable `len`
    //         bytes, stable for the call, runner thread) is exactly what `flush_inner` requires.
    unsafe { flush_inner(buffer, len) }
}

/// Copies the UTF-8 message of the last failed flush on this thread. Returns the
/// full message length; writes nothing when `capacity` is smaller than that.
///
/// # Safety
/// `buffer` points to `capacity` writable bytes, exclusively borrowed for this call.
#[no_mangle]
pub unsafe extern "C" fn dotnative_last_error(buffer: *mut u8, capacity: usize) -> usize {
    // SAFETY: caller guarantees `capacity` writable bytes.
    LAST_ERROR.with(|e| unsafe { write_out(buffer, capacity, e.borrow().as_bytes()) })
}

/// Original v1 C ABI kept for existing runners: any failure aborts the process.
///
/// # Safety
/// Same contract as `dotnative_flush`.
#[no_mangle]
pub unsafe extern "C" fn flush_commands(buffer: *const u8, len: usize) {
    // SAFETY: Same contract as `dotnative_flush`, which this function forwards to unchanged.
    if unsafe { flush_inner(buffer, len) } != FLUSH_OK {
        std::process::abort();
    }
}

#[cfg(test)]
#[allow(
    clippy::unwrap_used,
    clippy::cast_possible_truncation,
    clippy::cast_possible_wrap,
    clippy::cast_sign_loss
)]
mod tests {
    use super::*;

    #[test]
    fn last_error_probe_reports_length_and_copies_only_when_it_fits() {
        LAST_ERROR.with(|e| *e.borrow_mut() = "boom".into());
        let mut out = [7u8; 4];
        // SAFETY: `out` is a live 4-byte array, so every capacity passed (at most 4) is writable; the
        //         null call passes capacity 0 and `write_out` never dereferences a null buffer.
        unsafe {
            assert_eq!(dotnative_last_error(out.as_mut_ptr(), 3), 4);
            assert_eq!(out, [7; 4]);
            assert_eq!(dotnative_last_error(std::ptr::null_mut(), 0), 4);
            assert_eq!(dotnative_last_error(out.as_mut_ptr(), 4), 4);
        }
        assert_eq!(&out, b"boom");
    }

    #[test]
    fn borrow_bytes_rejects_null_and_oversized_and_allows_empty_dangling() {
        let data = [1u8, 2, 3];
        // SAFETY: `data` is a live 3-byte array. Calls that pass null, an oversized length or length 0
        //         with a dangling pointer are rejected or short-circuited before any read.
        unsafe {
            assert!(borrow_bytes(std::ptr::null(), 3, 16).is_none());
            assert!(borrow_bytes(std::ptr::null(), 0, 16).is_none());
            assert!(borrow_bytes(data.as_ptr(), 17, 16).is_none());
            assert!(borrow_bytes(data.as_ptr(), usize::MAX, usize::MAX).is_none());
            assert_eq!(borrow_bytes(data.as_ptr(), 3, 16), Some(&data[..]));
            assert_eq!(
                borrow_bytes(std::ptr::NonNull::<u8>::dangling().as_ptr(), 0, 16),
                Some(&[][..])
            );
        }
    }

    #[test]
    fn write_out_reports_required_length_and_writes_only_when_it_fits() {
        let mut out = [9u8; 4];
        // SAFETY: `out` is a live 4-byte array and no capacity exceeds 4; `write_out` skips the copy for a
        //         null buffer, a capacity smaller than the data, or empty data.
        unsafe {
            assert_eq!(write_out(out.as_mut_ptr(), 2, b"abc"), 3);
            assert_eq!(out, [9; 4]);
            assert_eq!(write_out(std::ptr::null_mut(), 8, b"abc"), 3);
            assert_eq!(write_out(out.as_mut_ptr(), 3, b"abc"), 3);
            assert_eq!(&out[..3], b"abc");
            assert_eq!(write_out(std::ptr::null_mut(), 0, b""), 0);
        }
    }
}
