//! Packaged application assets. On Android they are APK assets read through the NDK
//! `AAssetManager`: uncompressed entries are memory-mapped from the APK, compressed
//! ones are inflated once. The bytes stay in native memory; managed code reads them
//! in place. Other platforms ship assets as managed resources and report none here.
use std::ffi::c_void;

/// Longest asset name accepted from callers, in bytes.
const NAME_MAX: usize = 4096;

/// Borrows an asset name from caller memory; `None` when null or above `NAME_MAX`.
///
/// # Safety
/// `name` is readable for `name_len` bytes for the duration of the call.
unsafe fn name_bytes<'a>(name: *const u8, name_len: usize) -> Option<&'a [u8]> {
    // SAFETY: Callers of `name_bytes` are the `unsafe extern "C"` exports below, whose contract is that
    //         `name` is null or readable for `name_len` bytes during the call; `borrow_bytes` rejects
    //         null and lengths above `NAME_MAX` before reading.
    unsafe { crate::ffi::borrow_bytes(name, name_len, NAME_MAX) }
}

/// Opens the asset `name` (UTF-8, `name_len` bytes). On success returns a handle and
/// sets `*data`/`*length`; the bytes stay valid until `dotnative_asset_close`.
/// Returns null when the asset does not exist or the platform has no asset store.
///
/// # Safety
/// `name` is readable for `name_len` bytes; `data` and `length` are writable.
#[no_mangle]
pub unsafe extern "C" fn dotnative_asset_open(
    name: *const u8,
    name_len: usize,
    data: *mut *const u8,
    length: *mut u64,
) -> *mut c_void {
    if data.is_null() || length.is_null() {
        return std::ptr::null_mut();
    }
    // SAFETY: `dotnative_asset_open`'s contract: `name` is readable for `name_len` bytes during the call.
    let Some(name) = (unsafe { name_bytes(name, name_len) }) else {
        return std::ptr::null_mut();
    };
    match imp::open(name) {
        Some((handle, bytes, len)) => {
            // SAFETY: `data` and `length` were checked non-null above and are writable per the export's contract.
            unsafe {
                *data = bytes;
                *length = len;
            }
            handle
        }
        None => std::ptr::null_mut(),
    }
}

/// 1 when the asset `name` exists, else 0. Unlike `dotnative_asset_open` it reads nothing, so
/// a compressed asset is not inflated.
///
/// # Safety
/// `name` is readable for `name_len` bytes.
#[no_mangle]
pub unsafe extern "C" fn dotnative_asset_exists(name: *const u8, name_len: usize) -> i32 {
    // SAFETY: `dotnative_asset_exists`'s contract: `name` is readable for `name_len` bytes during the call.
    i32::from(unsafe { name_bytes(name, name_len) }.is_some_and(imp::exists))
}

/// Releases a handle returned by `dotnative_asset_open`; its bytes become invalid.
///
/// # Safety
/// `handle` is null or a handle that has not been closed yet.
#[no_mangle]
pub unsafe extern "C" fn dotnative_asset_close(handle: *mut c_void) {
    if !handle.is_null() {
        imp::close(handle);
    }
}

#[cfg(target_os = "android")]
pub(crate) use imp::init;

#[cfg(target_os = "android")]
mod imp {
    use jni::{objects::GlobalRef, objects::JObject, JNIEnv};
    use std::{ffi::c_void, sync::OnceLock};

    #[repr(C)]
    struct AAssetManager {
        _private: [u8; 0],
    }
    #[repr(C)]
    struct AAsset {
        _private: [u8; 0],
    }
    const AASSET_MODE_STREAMING: i32 = 2;
    const AASSET_MODE_BUFFER: i32 = 3;
    #[link(name = "android")]
    extern "C" {
        fn AAssetManager_fromJava(
            env: *mut jni::sys::JNIEnv,
            manager: jni::sys::jobject,
        ) -> *mut AAssetManager;
        fn AAssetManager_open(
            manager: *mut AAssetManager,
            name: *const std::ffi::c_char,
            mode: i32,
        ) -> *mut AAsset;
        fn AAsset_getBuffer(asset: *mut AAsset) -> *const c_void;
        fn AAsset_getLength64(asset: *mut AAsset) -> i64;
        fn AAsset_close(asset: *mut AAsset);
    }

    /// The application AssetManager (kept alive by the GlobalRef) and its NDK view.
    struct Store {
        manager: *mut AAssetManager,
        _java: GlobalRef,
    }
    // SAFETY: AAssetManager is documented thread-safe and the GlobalRef pins its owner.
    unsafe impl Send for Store {}
    // SAFETY: Same reasoning as for `Send` above: AAssetManager is documented thread-safe and the
    //         GlobalRef pins its owner.
    unsafe impl Sync for Store {}
    static STORE: OnceLock<Store> = OnceLock::new();

    /// Captures the application's AssetManager. Called once from `NativeHost.start`.
    pub(crate) fn init(env: &mut JNIEnv, host: &JObject) -> jni::errors::Result<()> {
        if STORE.get().is_some() {
            return Ok(());
        }
        // The application context outlives every Activity, unlike the Activity's own
        // Resources, so the manager stays valid across activity recreation.
        let context = env
            .call_method(
                host,
                "getApplicationContext",
                "()Landroid/content/Context;",
                &[],
            )?
            .l()?;
        let assets = env
            .call_method(
                &context,
                "getAssets",
                "()Landroid/content/res/AssetManager;",
                &[],
            )?
            .l()?;
        let java = env.new_global_ref(&assets)?;
        // SAFETY: env is the current thread's JNIEnv and `java` is a live AssetManager.
        let manager = unsafe { AAssetManager_fromJava(env.get_raw(), java.as_obj().as_raw()) };
        if !manager.is_null() {
            let _ = STORE.set(Store {
                manager,
                _java: java,
            });
        }
        Ok(())
    }

    pub(super) fn open(name: &[u8]) -> Option<(*mut c_void, *const u8, u64)> {
        let store = STORE.get()?;
        let name = std::ffi::CString::new(name).ok()?;
        // SAFETY: the manager is live; BUFFER mode makes getBuffer valid until close.
        unsafe {
            let asset = AAssetManager_open(store.manager, name.as_ptr(), AASSET_MODE_BUFFER);
            if asset.is_null() {
                return None;
            }
            let bytes = AAsset_getBuffer(asset);
            let length = AAsset_getLength64(asset);
            // A negative length is the NDK's error value.
            let Some(length) = u64::try_from(length).ok().filter(|_| !bytes.is_null()) else {
                AAsset_close(asset);
                return None;
            };
            Some((asset.cast(), bytes.cast(), length))
        }
    }

    pub(super) fn exists(name: &[u8]) -> bool {
        let Some(store) = STORE.get() else {
            return false;
        };
        let Ok(name) = std::ffi::CString::new(name) else {
            return false;
        };
        // SAFETY: the manager is live. STREAMING mode opens the entry without reading it.
        unsafe {
            let asset = AAssetManager_open(store.manager, name.as_ptr(), AASSET_MODE_STREAMING);
            if asset.is_null() {
                return false;
            }
            AAsset_close(asset);
            true
        }
    }

    pub(super) fn close(handle: *mut c_void) {
        // SAFETY: the caller passes a handle from `open` exactly once.
        unsafe { AAsset_close(handle.cast()) };
    }
}

#[cfg(not(target_os = "android"))]
mod imp {
    use std::ffi::c_void;
    pub(super) fn open(_name: &[u8]) -> Option<(*mut c_void, *const u8, u64)> {
        None
    }
    pub(super) fn exists(_name: &[u8]) -> bool {
        false
    }
    pub(super) fn close(_handle: *mut c_void) {}
}

#[cfg(all(test, not(target_os = "android")))]
mod tests {
    #[test]
    fn names_above_the_cap_are_rejected_before_any_read() {
        let dangling = std::ptr::NonNull::<u8>::dangling().as_ptr();
        // SAFETY: Oversized, null and zero-length inputs are rejected or short-circuited before any read;
        //         the one length that reads (`NAME_MAX`) is backed by the live `long` vector.
        unsafe {
            assert!(super::name_bytes(dangling, super::NAME_MAX + 1).is_none());
            assert!(super::name_bytes(dangling, usize::MAX).is_none());
            assert!(super::name_bytes(std::ptr::null(), 3).is_none());
            assert_eq!(super::name_bytes(dangling, 0), Some(&[][..]));
            let long = vec![b'a'; super::NAME_MAX];
            assert_eq!(
                super::name_bytes(long.as_ptr(), long.len()).map(<[u8]>::len),
                Some(super::NAME_MAX)
            );
            let (mut data, mut length) = (std::ptr::null(), 0u64);
            let open =
                super::dotnative_asset_open(dangling, super::NAME_MAX + 1, &mut data, &mut length);
            assert!(open.is_null());
            assert_eq!(
                super::dotnative_asset_exists(dangling, super::NAME_MAX + 1),
                0
            );
        }
    }

    #[test]
    fn exists_is_false_without_an_asset_store() {
        let name = b"app/missing.ttf";
        assert_eq!(
            // SAFETY: `name` is a live array and `name.len()` its length.
            unsafe { super::dotnative_asset_exists(name.as_ptr(), name.len()) },
            0
        );
        assert_eq!(
            // SAFETY: A null pointer is rejected by `borrow_bytes` before any read.
            unsafe { super::dotnative_asset_exists(std::ptr::null(), 0) },
            0
        );
    }
}
