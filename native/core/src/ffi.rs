//! Shared checks for the C ABI: borrowing caller memory and copying results out.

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

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn borrow_bytes_rejects_null_and_oversized_and_allows_empty_dangling() {
        let data = [1u8, 2, 3];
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
