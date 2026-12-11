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
/// Drops the registered bridge (and its class `GlobalRef`) when the session stops.
pub(super) fn release_bridge() {
    PLUGIN_BRIDGE.with(|slot| slot.borrow_mut().take());
}
