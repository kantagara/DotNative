//! Plugin-owned native views placed in a layout slot.
//!
//! `create` returns one owning reference. The host releases it after `detach`.
//! `detach` and `rebind` may be null. Registration and invocation stay on the
//! runner thread that owns the engine. An unknown type leaves the slot empty.

#[cfg(not(any(target_os = "android", target_os = "windows")))]
use std::ptr::NonNull;
use std::{cell::RefCell, collections::HashMap, ffi::c_void};

type Create = unsafe extern "C" fn(u32, *mut c_void) -> *mut c_void;
type Detach = unsafe extern "C" fn(u32, *mut c_void, *mut c_void);
type Rebind = unsafe extern "C" fn(u32, u32, *mut c_void, *mut c_void);

// The Android and Windows adapters never host plugin views; only the registration
// export builds a `Factory` there.
#[cfg_attr(any(target_os = "android", target_os = "windows"), allow(dead_code))]
#[derive(Clone, Copy)]
struct Factory {
    create: Create,
    detach: Option<Detach>,
    rebind: Option<Rebind>,
    context: *mut c_void,
}

thread_local! {
    static REGISTRY: RefCell<HashMap<String, Factory>> = RefCell::new(HashMap::new());
}

pub(crate) fn valid_type(name: &str) -> bool {
    (1..=64).contains(&name.len())
        && name
            .bytes()
            .all(|byte| byte.is_ascii_alphanumeric() || matches!(byte, b'.' | b'_' | b'-'))
}

#[cfg(not(any(target_os = "android", target_os = "windows")))]
fn factory(type_name: &str) -> Option<Factory> {
    REGISTRY.with(|registry| registry.borrow().get(type_name).copied())
}

#[cfg(not(any(target_os = "android", target_os = "windows")))]
pub(crate) fn create(node_id: u32, type_name: &str) -> Option<NonNull<c_void>> {
    let factory = factory(type_name)?;
    // SAFETY: `create` was registered through `dotnative_register_platform_view`, whose contract keeps
    //         it valid until process exit and calls it only on the owning thread (the registry is
    //         thread-local); `context` is the pointer supplied with that registration.
    NonNull::new(unsafe { (factory.create)(node_id, factory.context) })
}

#[cfg(not(any(target_os = "android", target_os = "windows")))]
pub(crate) fn detach(node_id: u32, type_name: &str, view: *const c_void) {
    if view.is_null() {
        return;
    }
    if let Some(factory) = factory(type_name) {
        if let Some(detach) = factory.detach {
            // SAFETY: `detach` was registered with `factory.context`, which is passed back unchanged. `view` is
            //         non-null (checked above) and is the pointer this factory's `create` returned for the node.
            unsafe { detach(node_id, view.cast_mut(), factory.context) };
        }
    }
}

#[cfg(not(any(target_os = "android", target_os = "windows")))]
pub(crate) fn rebind(old_id: u32, new_id: u32, type_name: &str, view: *const c_void) {
    if old_id == new_id || view.is_null() {
        return;
    }
    if let Some(factory) = factory(type_name) {
        if let Some(rebind) = factory.rebind {
            // SAFETY: `rebind` was registered with `factory.context`, which is passed back unchanged. `view` is
            //         non-null (checked above) and is the pointer this factory's `create` returned for the node.
            unsafe { rebind(old_id, new_id, view.cast_mut(), factory.context) };
        }
    }
}

/// # Safety
/// `name` points at `name_len` readable bytes. Callbacks, when non-null, stay
/// valid until process exit and are invoked only on this thread.
#[no_mangle]
pub unsafe extern "C" fn dotnative_register_platform_view(
    name: *const u8,
    name_len: usize,
    create: Option<Create>,
    detach: Option<Detach>,
    rebind: Option<Rebind>,
    context: *mut c_void,
) -> i32 {
    let Some(create) = create else {
        return -1;
    };
    if crate::bind_thread().is_err() {
        return -1;
    }
    // SAFETY: `dotnative_register_platform_view`'s contract: `name` is readable for `name_len` bytes
    //         during the call; `borrow_bytes` rejects null and lengths above 64 before reading.
    let Some(bytes) = (unsafe { crate::ffi::borrow_bytes(name, name_len, 64) }) else {
        return -1;
    };
    let Ok(name) = std::str::from_utf8(bytes) else {
        return -1;
    };
    if !valid_type(name) {
        return -1;
    }
    REGISTRY.with(|registry| {
        let mut registry = registry.borrow_mut();
        if registry.len() >= 64 && !registry.contains_key(name) {
            return -1;
        }
        registry.insert(
            name.to_string(),
            Factory {
                create,
                detach,
                rebind,
                context,
            },
        );
        0
    })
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

    unsafe extern "C" fn create(_: u32, _: *mut c_void) -> *mut c_void {
        std::ptr::null_mut()
    }

    #[test]
    fn registration_rejects_bad_names_without_reading_them() {
        let dangling = std::ptr::NonNull::<u8>::dangling().as_ptr();
        // SAFETY: Null, zero-length and oversized names are rejected before any read; the reading calls
        //         pass literals with their real lengths. `create` is a valid fn pointer and the context is null.
        let register = |name: *const u8, len: usize| unsafe {
            dotnative_register_platform_view(
                name,
                len,
                Some(create),
                None,
                None,
                std::ptr::null_mut(),
            )
        };
        assert_eq!(register(std::ptr::null(), 4), -1);
        assert_eq!(register(dangling, 0), -1);
        assert_eq!(register(dangling, 65), -1);
        assert_eq!(register(b"ok.view".as_ptr(), 7), 0);
        let _foreign = crate::ForeignThread::enter();
        assert_eq!(register(b"other.view".as_ptr(), 10), -1);
    }
}
