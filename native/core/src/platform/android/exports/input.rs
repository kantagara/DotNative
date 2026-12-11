//! Input and locale reports from `NativeHost`.
use crate::platform::android::{context, err, log, on_main_thread, LOG_ERROR, MAIN_THREAD};
use jni::{
    objects::JClass,
    sys::{jfloat, jint},
    JNIEnv,
};

#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_click(
    _env: JNIEnv,
    _class: JClass,
    id: jint,
) {
    if on_main_thread("click") {
        crate::events::enqueue(id as u32);
    }
}
#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_event(
    mut env: JNIEnv,
    _class: JClass,
    id: jint,
    kind: jint,
    value: jfloat,
    text: jni::objects::JString,
) {
    if !on_main_thread("event") {
        return;
    }
    let text: String = if text.is_null() {
        String::new()
    } else {
        match env.get_string(&text) {
            Ok(s) => s.into(),
            Err(error) => {
                context("event", id as u32);
                let _ = err(error);
                return;
            }
        }
    };
    crate::events::emit(id as u32, kind as u32, value, text);
}

/// Locale report: newline-separated BCP-47 tags (formatting locale first,
/// then preferred languages) and the configuration layout direction (1/2).
#[no_mangle]
pub extern "system" fn Java_com_dotnative_runtime_NativeHost_locale(
    mut env: JNIEnv,
    _class: JClass,
    tags: jni::objects::JString,
    direction: jint,
) -> jint {
    // NativeHost.startWhenReady calls syncLocale() before start(), when MAIN_THREAD is
    // not recorded yet and the first report must still be stored. Only reject a call
    // from a thread other than the recorded main thread.
    if MAIN_THREAD
        .get()
        .is_some_and(|main| *main != std::thread::current().id())
    {
        log(
            LOG_ERROR,
            "NativeHost.locale called off the main thread; report dropped",
        );
        return -1;
    }
    let tags: String = match env.get_string(&tags) {
        Ok(s) => s.into(),
        Err(_) => return -1,
    };
    let mut lines = tags.lines();
    let locale = lines.next().unwrap_or_default();
    if !(1..=2).contains(&direction) || crate::locale::normalize(locale).is_none() {
        return -1;
    }
    crate::locale::publish(locale, lines, Some(direction == 2));
    0
}
