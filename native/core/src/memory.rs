//! Gives memory that nothing uses any more back to the system.
//!
//! Allocators keep freed pages for later. After a long feed that is tens of megabytes on a
//! phone, which count against the application while it is idle.

/// Collects platform garbage and returns freed pages to the system. Takes milliseconds:
/// call it from a background thread while the UI is quiet. Any thread.
#[no_mangle]
pub extern "C" fn dotnative_release_memory() {
    #[cfg(target_os = "android")]
    {
        // Views and bitmaps own native memory, so its pages are only free after this.
        crate::platform::android::release_unused_memory();
        allocator::purge();
    }
    #[cfg(target_os = "ios")]
    {
        main_queue::run(crate::platform::ios::release_unused_images);
        allocator::purge();
    }
}

#[cfg(target_os = "ios")]
mod main_queue {
    use std::ffi::c_void;

    extern "C" {
        static _dispatch_main_q: c_void;
        fn dispatch_async_f(
            queue: *const c_void,
            context: *mut c_void,
            work: extern "C" fn(*mut c_void),
        );
    }

    /// Runs `work` on the main thread soon.
    pub(super) fn run(work: fn()) {
        extern "C" fn call(context: *mut c_void) {
            // SAFETY: `context` is the function pointer that `run` passed below.
            let work = unsafe { std::mem::transmute::<*mut c_void, fn()>(context) };
            work();
        }
        // SAFETY: the main queue is a static of libdispatch, valid for the process lifetime.
        unsafe { dispatch_async_f(&raw const _dispatch_main_q, work as *mut c_void, call) };
    }
}

#[cfg(target_os = "android")]
mod allocator {
    use std::ffi::{c_char, c_int, c_void};

    type MallocOption = unsafe extern "C" fn(option: c_int, value: c_int) -> c_int;

    extern "C" {
        fn dlsym(library: *mut c_void, symbol: *const c_char) -> *mut c_void;
    }
    /// `M_PURGE_ALL` of bionic's malloc.h, API 34: also what threads and size classes cache.
    const PURGE_ALL: c_int = -104;
    /// `M_PURGE`, API 28.
    const PURGE: c_int = -101;

    pub(super) fn purge() {
        // Looked up at run time: the library also links against API levels without `mallopt`.
        // SAFETY: a null library (`RTLD_DEFAULT` on 64-bit) searches the loaded ones, and the
        // name is a C string.
        let symbol = unsafe { dlsym(std::ptr::null_mut(), c"mallopt".as_ptr()) };
        if symbol.is_null() {
            return;
        }
        // SAFETY: bionic declares `int mallopt(int, int)`. It is thread-safe and returns 0 for
        // an option it does not know.
        unsafe {
            let mallopt = std::mem::transmute::<*mut c_void, MallocOption>(symbol);
            if mallopt(PURGE_ALL, 0) == 0 {
                mallopt(PURGE, 0);
            }
        }
    }
}

#[cfg(target_os = "ios")]
mod allocator {
    use std::ffi::c_void;

    extern "C" {
        fn malloc_zone_pressure_relief(zone: *mut c_void, goal: usize) -> usize;
    }

    pub(super) fn purge() {
        // SAFETY: thread-safe; a null zone means all zones and a goal of 0 as much as possible.
        unsafe { malloc_zone_pressure_relief(std::ptr::null_mut(), 0) };
    }
}
