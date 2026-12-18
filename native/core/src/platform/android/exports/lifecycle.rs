//! Session lifecycle and host settings: start, stop, size, insets, tick,
//! activity state, theme and accessibility settings.
use super::plugins;
use crate::platform::android::{controls, initialize, log, take_exception, LOG_ERROR, REGISTRY};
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
#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_start(
    mut env: JNIEnv,
    _class: JClass,
    host: JObject,
    w: jfloat,
    h: jfloat,
) -> jint {
    let result = initialize(&mut env, &host);
    match result {
        // Android can lay out the replacement Activity before the previous
        // Activity's onDestroy releases the process-wide native session.
        Err(error) if is_already_initialized(&error) => return 1,
        Err(error) => {
            let _ = take_exception();
            log(LOG_ERROR, &format!("start failed: {error}"));
            return -1;
        }
        Ok(()) => {}
    }
    // Plugin channels must exist before the app is constructed: its startup code calls plugins
    // (preferences, session storage) synchronously from the constructor.
    if let Err(error) = env.call_method(&host, "registerPlugins", "()V", &[]) {
        let _ = take_exception();
        log(LOG_ERROR, &format!("plugin registration failed: {error}"));
        return -1;
    }
    // SAFETY: scalar-only call into the host runtime's exported entry point (no pointers);
    // JNI calls this on the Activity's main thread, the thread the runtime is bound to.
    unsafe { dotnative_app_start(w, h) }
}
#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_resize(
    _env: JNIEnv,
    _class: JClass,
    w: jfloat,
    h: jfloat,
) -> jint {
    // SAFETY: scalar-only call into the host runtime's exported entry point (no pointers);
    // JNI calls this on the Activity's main thread, the thread the runtime is bound to.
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
    // JNI calls this on the Activity's main thread, the thread the runtime is bound to.
    unsafe { dotnative_app_insets(top, bottom, keyboard) }
}
#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_tick(
    _env: JNIEnv,
    _class: JClass,
) -> jint {
    // SAFETY: scalar-only call into the host runtime's exported entry point (no pointers);
    // JNI calls this on the Activity's main thread, the thread the runtime is bound to.
    unsafe { dotnative_app_tick() }
}
#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_stop(
    _env: JNIEnv,
    _class: JClass,
) -> jint {
    // A stop that arrives while a flush (or another registry use) is on the stack
    // must not panic on a RefCell borrow. Status 1 makes NativeHost.pollStop retry
    // in 10 ms (the same status a not-yet-released session uses), so it is the
    // right answer here; any other nonzero status would reach check() and crash.
    // Checked before the managed stop so the session is not half torn down.
    let busy = REGISTRY.with(|r| r.try_borrow_mut().is_err())
        || crate::session::ENGINE.with(|e| e.try_borrow_mut().is_err());
    if busy {
        log(
            LOG_ERROR,
            "stop deferred: the registry or engine is borrowed by a flush in progress",
        );
        return 1;
    }
    // SAFETY: FFI call with no arguments; the managed host owns its own state.
    let result = unsafe { dotnative_app_stop() };
    if result == 0 {
        crate::plugins::detach();
        plugins::release_bridge();
        crate::events::clear();
        controls::reset();
        crate::locale::reset();
        // Dropping the registry and the engine's measurer releases every view
        // GlobalRef and the cached class references of this session.
        // Both were verified free above and nothing in between can borrow them;
        // if that ever changes, report a retry instead of panicking.
        let released = REGISTRY.with(|r| r.try_borrow_mut().map(|mut r| r.take()).is_ok())
            && crate::session::ENGINE.with(|e| e.try_borrow_mut().map(|mut e| e.take()).is_ok());
        if !released {
            log(LOG_ERROR, "stop could not release the session: borrowed");
            return 1;
        }
    } else if result < 0 {
        log(LOG_ERROR, &format!("stop failed with status {result}"));
    }
    result
}
#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_activity(
    _env: JNIEnv,
    _class: JClass,
    activity: jint,
) -> jint {
    // SAFETY: scalar-only call into the host runtime's exported entry point (no pointers);
    // JNI calls this on the Activity's main thread, the thread the runtime is bound to.
    unsafe { dotnative_app_activity(activity) }
}

#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_systemTheme(
    _env: JNIEnv,
    _class: JClass,
    theme: jint,
) -> jint {
    // SAFETY: scalar-only call into the host runtime's exported entry point (no pointers);
    // JNI calls this on the Activity's main thread, the thread the runtime is bound to.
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
    // JNI calls this on the Activity's main thread, the thread the runtime is bound to.
    unsafe { dotnative_app_accessibility(motion, scale, contrast) }
}
