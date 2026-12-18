//! The one JNI bridge for all plugin channels.
use crate::platform::android::{log, take_exception, LOG_ERROR};
use jni::{
    objects::{GlobalRef, JClass, JValue},
    sys::jint,
    JNIEnv, JavaVM,
};
use std::{cell::RefCell, sync::Arc};

// One JNI bridge for all plugins. Native SDKs copy borrowed request bytes before
// returning; no per-plugin JNI functions are required.
thread_local! {
    static PLUGIN_BRIDGE: RefCell<Option<(Arc<JavaVM>, GlobalRef)>> = const { RefCell::new(None) };
}
// SAFETY (caller contract): the plugin runtime passes `bytes` valid for `len` bytes for
// the duration of the call and invokes this on the thread that registered the channel.
unsafe extern "C" fn dispatch_plugin(bytes: *const u8, len: usize) {
    let bridge = PLUGIN_BRIDGE.with(|slot| slot.borrow().clone());
    if let Some((vm, class)) = bridge {
        if let Ok(mut env) = vm.attach_current_thread() {
            let result = env.with_local_frame(8, |env| -> jni::errors::Result<()> {
                let data =
                    // SAFETY: the plugin runtime guarantees `bytes` points to `len` readable bytes for the
                    // duration of this callback; the slice is copied into a Java array before returning.
                    env.byte_array_from_slice(unsafe { std::slice::from_raw_parts(bytes, len) })?;
                let class: &JClass = class.as_obj().into();
                env.call_static_method(class, "dispatch", "([B)V", &[JValue::Object(&data)])?;
                Ok(())
            });
            if let Err(error) = result {
                let cause = take_exception().unwrap_or_else(|| error.to_string());
                log(LOG_ERROR, &format!("plugin dispatch failed: {cause}"));
                let _ = env.exception_clear();
            }
        }
    }
}
#[no_mangle]
pub extern "system" fn Java_com_dotnative_plugins_NativeChannels_registerNative(
    env: JNIEnv,
    class: JClass,
    id: jint,
) -> jint {
    let bridge = (|| -> jni::errors::Result<_> {
        Ok((Arc::new(env.get_java_vm()?), env.new_global_ref(class)?))
    })();
    let Ok(bridge) = bridge else {
        log(LOG_ERROR, "plugin channel registration failed");
        return -1;
    };
    PLUGIN_BRIDGE.with(|slot| *slot.borrow_mut() = Some(bridge));
    crate::plugins::dotnative_register_channel(id as u32, Some(dispatch_plugin))
}
#[no_mangle]
pub extern "system" fn Java_com_dotnative_plugins_NativeChannels_nativeReply(
    env: JNIEnv,
    _class: JClass,
    bytes: jni::objects::JByteArray,
) -> jint {
    let Ok(length) = env.get_array_length(&bytes) else {
        return -1;
    };
    if !(13..=1048588).contains(&length) {
        return -1;
    }
    let Ok(bytes) = env.convert_byte_array(bytes) else {
        return -1;
    };
    // SAFETY: pointer and length come from the same live Vec, which outlives the call;
    // the callee copies the bytes before returning.
    unsafe { crate::plugins::dotnative_plugin_reply(bytes.as_ptr(), bytes.len()) }
}
/// Native to C# async host call (`dotnative_host_post`). Any thread. 0 queued, 2 queue full, -1 invalid.
#[no_mangle]
pub extern "system" fn Java_com_dotnative_plugins_NativeChannels_nativeHostPost(
    env: JNIEnv,
    _class: JClass,
    bytes: jni::objects::JByteArray,
) -> jint {
    let Ok(length) = env.get_array_length(&bytes) else {
        return -1;
    };
    if !(16..=1048592).contains(&length) {
        return -1;
    }
    let Ok(bytes) = env.convert_byte_array(bytes) else {
        return -1;
    };
    // SAFETY: pointer and length come from the same live Vec, which outlives the call;
    // the callee copies the bytes before returning.
    unsafe { crate::plugins::dotnative_host_post(bytes.as_ptr(), bytes.len()) }
}
/// `dotnative_host_reply_fn` target: stores one copy of the reply in the caller's `Option<Vec<u8>>`.
unsafe extern "C" fn collect_host_reply(
    context: *mut std::ffi::c_void,
    reply: *const u8,
    length: usize,
) {
    // SAFETY: `context` is the `&mut Option<Vec<u8>>` that `nativeHostInvoke` passed, alive for the whole
    // `dotnative_host_invoke` call; the core invokes this synchronously on that thread.
    let slot = unsafe { &mut *context.cast::<Option<Vec<u8>>>() };
    // SAFETY: the core passes `reply` valid for `length` bytes for the duration of this callback.
    *slot = Some(unsafe { std::slice::from_raw_parts(reply, length) }.to_vec());
}
/// Native to C# synchronous host call (`dotnative_host_invoke`) on the calling thread.
///
/// Returns the reply bytes `[call id u64][status u32][value]` (at least 13 bytes) when the call
/// completed. Otherwise: `null` for status 1 (no host registered), and a one-byte array holding the
/// status for everything else (3 = preview round trip timed out, 0xFF = -1 invalid request or JNI
/// failure). A reply is never one byte long, so the two shapes cannot be confused.
#[no_mangle]
pub extern "system" fn Java_com_dotnative_plugins_NativeChannels_nativeHostInvoke(
    mut env: JNIEnv,
    _class: JClass,
    bytes: jni::objects::JByteArray,
) -> jni::sys::jbyteArray {
    let failure = |env: &mut JNIEnv, status: u8| {
        env.byte_array_from_slice(&[status])
            .map_or(std::ptr::null_mut(), |array| array.into_raw())
    };
    let Ok(length) = env.get_array_length(&bytes) else {
        return failure(&mut env, 0xFF);
    };
    if !(16..=1048592).contains(&length) {
        return failure(&mut env, 0xFF);
    }
    let Ok(bytes) = env.convert_byte_array(bytes) else {
        return failure(&mut env, 0xFF);
    };
    let mut answer: Option<Vec<u8>> = None;
    // SAFETY: `bytes` is a live Vec for the call; `answer` outlives the call and is only touched by
    // `collect_host_reply`, which the core invokes synchronously on this thread.
    let status = unsafe {
        crate::plugins::dotnative_host_invoke(
            bytes.as_ptr(),
            bytes.len(),
            Some(collect_host_reply),
            std::ptr::addr_of_mut!(answer).cast(),
        )
    };
    match (status, answer) {
        (0, Some(reply)) => env
            .byte_array_from_slice(&reply)
            .map_or(std::ptr::null_mut(), |array| array.into_raw()),
        (1, _) => std::ptr::null_mut(),
        (3, _) => failure(&mut env, 3),
        _ => failure(&mut env, 0xFF),
    }
}
/// Drops the registered bridge (and its class `GlobalRef`) when the session stops.
pub(super) fn release_bridge() {
    PLUGIN_BRIDGE.with(|slot| slot.borrow_mut().take());
}
