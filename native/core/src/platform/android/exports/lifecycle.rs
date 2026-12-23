//! Session lifecycle and host settings: start, stop, size, insets, tick,
//! activity state, theme and accessibility settings.
use super::plugins;
use crate::platform::android::{
    controls, initialize, layout, log, presentation, take_exception, LOG_ERROR, REGISTRY,
};
use crate::session::is_already_initialized;
use jni::{
    objects::{JClass, JObject},
    sys::{jfloat, jint},
    JNIEnv,
};

extern "C" {
    fn dotnative_app_start(w: f32, h: f32) -> i32;
    fn dotnative_app_resize(w: f32, h: f32) -> i32;
    fn dotnative_app_insets(top: f32, bottom: f32, keyboard: f32) -> i32;
    fn dotnative_app_tick() -> i32;
    fn dotnative_app_stop() -> i32;
    fn dotnative_app_activity(activity: i32) -> i32;
    fn dotnative_app_system_theme(theme: i32) -> i32;
    fn dotnative_app_accessibility(motion: i32, scale: f32, contrast: i32) -> i32;
}
/// Main thread, before `start`. Status 1 means that an earlier session is not released yet.
#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_attach(
    mut env: JNIEnv,
    _class: JClass,
    host: JObject,
) -> jint {
    match initialize(&mut env, &host) {
        Ok(()) => 0,
        // Android can lay out the replacement Activity before the previous
        // Activity's onDestroy releases the process-wide native session.
        Err(error) if is_already_initialized(&error) => 1,
        Err(error) => {
            let _ = take_exception();
            log(LOG_ERROR, &format!("attach failed: {error}"));
            -1
        }
    }
}
/// The app's thread, which owns the engine from here on.
#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_start(
    mut env: JNIEnv,
    _class: JClass,
    host: JObject,
    w: jfloat,
    h: jfloat,
) -> jint {
    if let Err(error) = layout::initialize(&mut env, &host) {
        let _ = take_exception();
        log(LOG_ERROR, &format!("start failed: {error}"));
        return -1;
    }
    // SAFETY: scalar-only call into the host runtime's exported entry point (no pointers);
    // JNI calls this on the app's thread, which the runtime is bound to from here on.
    unsafe { dotnative_app_start(w, h) }
}
/// Main thread: shows what the app's thread committed.
#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_present(_env: JNIEnv, _class: JClass) {
    presentation::present_waiting();
}
#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_resize(
    _env: JNIEnv,
    _class: JClass,
    w: jfloat,
    h: jfloat,
) -> jint {
    // SAFETY: scalar-only call into the host runtime's exported entry point (no pointers);
    // JNI calls this on the app's thread, which the runtime is bound to.
    unsafe { dotnative_app_resize(w, h) }
}
#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_windowInsets(
    _env: JNIEnv,
    _class: JClass,
    top: jfloat,
    bottom: jfloat,
    keyboard: jfloat,
) -> jint {
    // SAFETY: scalar-only call into the host runtime's exported entry point (no pointers);
    // JNI calls this on the app's thread, which the runtime is bound to.
    unsafe { dotnative_app_insets(top, bottom, keyboard) }
}
#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_tick(
    _env: JNIEnv,
    _class: JClass,
) -> jint {
    // SAFETY: scalar-only call into the host runtime's exported entry point (no pointers);
    // JNI calls this on the app's thread, which the runtime is bound to.
    unsafe { dotnative_app_tick() }
}
#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_stop(
    _env: JNIEnv,
    _class: JClass,
) -> jint {
    // A stop that arrives while a flush is on the stack must not panic on a RefCell
    // borrow. Status 1 makes NativeHost.pollStop retry in 10 ms (the same status a
    // not-yet-released session uses), so it is the right answer here; any other
    // nonzero status would reach check() and crash.
    // Checked before the managed stop so the session is not half torn down.
    if layout::is_busy() {
        log(LOG_ERROR, "stop deferred: a flush is in progress");
        return 1;
    }
    // SAFETY: FFI call with no arguments; the managed host owns its own state.
    let result = unsafe { dotnative_app_stop() };
    if result == 0 {
        crate::plugins::detach();
        plugins::release_bridge();
        // Nothing since the check above can have borrowed the engine again.
        layout::release();
    } else if result < 0 {
        log(LOG_ERROR, &format!("stop failed with status {result}"));
    }
    result
}
/// Main thread, after `stop` succeeded: releases every view of the session. Status 1 asks to retry.
#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_detach(
    _env: JNIEnv,
    _class: JClass,
) -> jint {
    let released = REGISTRY.with(|r| r.try_borrow_mut().map(|mut r| r.take()).is_ok());
    if !released {
        log(LOG_ERROR, "detach deferred: a present is in progress");
        return 1;
    }
    presentation::reset();
    crate::events::clear();
    controls::reset();
    crate::locale::reset();
    0
}
#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_activity(
    _env: JNIEnv,
    _class: JClass,
    activity: jint,
) -> jint {
    // SAFETY: scalar-only call into the host runtime's exported entry point (no pointers);
    // JNI calls this on the app's thread, which the runtime is bound to.
    unsafe { dotnative_app_activity(activity) }
}

#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_systemTheme(
    _env: JNIEnv,
    _class: JClass,
    theme: jint,
) -> jint {
    // SAFETY: scalar-only call into the host runtime's exported entry point (no pointers);
    // JNI calls this on the app's thread, which the runtime is bound to.
    unsafe { dotnative_app_system_theme(theme) }
}
#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_accessibility(
    _env: JNIEnv,
    _class: JClass,
    motion: jint,
    scale: f32,
    contrast: jint,
) -> jint {
    // SAFETY: scalar-only call into the host runtime's exported entry point (no pointers);
    // JNI calls this on the app's thread, which the runtime is bound to.
    unsafe { dotnative_app_accessibility(motion, scale, contrast) }
}
