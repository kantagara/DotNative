//! UI-thread event handoff. No managed callback can reenter a Rust layout commit.
mod bindings;
#[cfg(test)]
mod gesture_tests;
pub(crate) mod kinds;
#[cfg(test)]
mod recycling_tests;
#[cfg(test)]
mod tests;

pub(crate) use bindings::retain_bindings;
#[cfg(test)]
use bindings::Bindings;
use bindings::BINDINGS;
#[cfg(any(test, not(target_os = "windows")))]
pub(crate) use bindings::{is_interacting, rebind};
use kinds::*;
use std::{cell::RefCell, collections::VecDeque};
struct Event {
    id: u32,
    kind: u32,
    value: f32,
    text: String,
}
thread_local! {static EVENTS:RefCell<VecDeque<Event>>=const{RefCell::new(VecDeque::new())};}
#[cfg(any(test, not(target_os = "windows")))]
pub(crate) fn enqueue(id: u32) {
    emit(id, EVENT_CLICK, 0., String::new());
}
const MAX_QUEUED_EVENTS: usize = 1024;
const MAX_EVENT_TEXT: usize = 1024 * 1024;
thread_local! { static DROPPED: std::cell::Cell<u64> = const { std::cell::Cell::new(0) }; }
fn report_dropped(reason: &str, kind: u32) {
    let count = DROPPED.with(|d| {
        d.set(d.get() + 1);
        d.get()
    });
    // Log the first drop and then every power of two to avoid flooding stderr.
    if count.is_power_of_two() {
        eprintln!("DotNative: dropped native event kind {kind} ({reason}); {count} dropped so far");
    }
}
#[cfg(test)]
pub(crate) fn dropped_for_test() -> u64 {
    DROPPED.with(|d| d.get())
}
pub(crate) fn emit(id: u32, kind: u32, value: f32, text: String) {
    if id == 0
        && !matches!(
            kind,
            EVENT_OPEN_URI | EVENT_OPEN_NOTIFICATION | EVENT_LOCALE_CHANGED
        )
    {
        return;
    }
    if text.len() > MAX_EVENT_TEXT || !value.is_finite() {
        report_dropped("invalid payload", kind);
        return;
    }
    // Dialog results carry a request ID, not a node ID: never rebind them.
    let id = BINDINGS.with(|b| {
        if kind == EVENT_DIALOG {
            return id;
        }
        let mut b = b.borrow_mut();
        let id = b.physical.get(&id).copied().unwrap_or(id);
        let bit = match kind {
            EVENT_FOCUS_CHANGED => 1,
            EVENT_PRESSED_CHANGED => 2,
            EVENT_HOVER_CHANGED => 4,
            _ => 0,
        };
        if bit != 0 {
            let state = b.interacting.entry(id).or_default();
            if value != 0. {
                *state |= bit;
            } else {
                *state &= !bit;
            }
            if *state == 0 {
                b.interacting.remove(&id);
            }
        }
        id
    });
    EVENTS.with(|q| {
        let mut q = q.borrow_mut();
        if matches!(kind, EVENT_OPEN_URI | EVENT_OPEN_NOTIFICATION)
            && q.iter()
                .filter(|e| matches!(e.kind, EVENT_OPEN_URI | EVENT_OPEN_NOTIFICATION))
                .count()
                >= 32
        {
            if let Some(index) = q
                .iter()
                .position(|e| matches!(e.kind, EVENT_OPEN_URI | EVENT_OPEN_NOTIFICATION))
            {
                q.remove(index);
            }
        }
        if matches!(
            kind,
            EVENT_SCROLL_CHANGED | EVENT_LAYOUT_MEASURED | EVENT_MODAL_DETENT_CHANGED
        ) {
            if let Some(index) = q.iter().position(|e| e.id == id && e.kind == kind) {
                q.remove(index);
            }
        }
        if matches!(kind, EVENT_PRESSED_CHANGED | EVENT_HOVER_CHANGED)
            && q.back()
                .is_some_and(|e| e.id == id && e.kind == kind && e.value == value)
        {
            return;
        }
        // Controlled inputs carry the full current value, so only the newest one
        // matters while it is still the last queued event (ordering is preserved).
        if matches!(
            kind,
            EVENT_TEXT_CHANGED | EVENT_VALUE_CHANGED | EVENT_DATE_CHANGED
        ) {
            if let Some(last) = q.back_mut().filter(|e| e.id == id && e.kind == kind) {
                last.value = value;
                last.text = text;
                return;
            }
        }
        // Continuous gesture reports (pan/pinch/rotation "changed") carry
        // cumulative values: replace the newest queued report of the same
        // recognizer unless a began/ended phase was queued after it.
        if coalesces(kind, value) {
            if let Some(last) = q.iter_mut().rev().find(|e| e.id == id && e.kind == kind) {
                if last.value == value {
                    last.text = text;
                    return;
                }
            }
        }
        if q.len() >= MAX_QUEUED_EVENTS {
            // A stalled managed loop (debugger, long handler) must not kill the app.
            // Shed the oldest lossy event; keep navigation and activation events.
            let index = q
                .iter()
                .position(|e| {
                    !matches!(
                        e.kind,
                        EVENT_NAVIGATION_SHOWN
                            | EVENT_NAVIGATION_STARTED
                            | EVENT_OPEN_URI
                            | EVENT_OPEN_NOTIFICATION
                            | EVENT_BACK_REQUESTED
                            ..=EVENT_MODAL_PRESENTED | EVENT_WEB_SCRIPT | EVENT_DIALOG
                    ) && !retained(e.kind, e.value)
                })
                .unwrap_or(0);
            if let Some(dropped) = q.remove(index) {
                report_dropped("queue full", dropped.kind);
            }
        }
        q.push_back(Event {
            id,
            kind,
            value,
            text,
        });
    });
}
#[cfg(target_os = "android")]
pub(crate) fn clear() {
    EVENTS.with(|q| q.borrow_mut().clear());
    BINDINGS.with(|b| *b.borrow_mut() = bindings::Bindings::default());
}
/// # Safety
/// buffer points to capacity writable bytes, exclusively borrowed for this call.
/// Returns required bytes without consuming if capacity is insufficient; 0 is empty.
#[no_mangle]
pub unsafe extern "C" fn dotnative_poll_event(buffer: *mut u8, capacity: usize) -> usize {
    if crate::bind_thread().is_err() {
        std::process::abort();
    }
    EVENTS.with(|q| {
        let mut q = q.borrow_mut();
        let Some(event) = q.front() else {
            return 0;
        };
        let length = 16 + event.text.len();
        if capacity < length {
            return length;
        }
        if buffer.is_null() {
            std::process::abort();
        }
        // SAFETY: `dotnative_poll_event`'s contract: a non-null `buffer` is writable for `capacity` bytes. It is
        //         non-null here (null aborts above) and `capacity >= length`, so `length` bytes are writable;
        //         nothing else aliases the buffer for this call.
        let out = unsafe { std::slice::from_raw_parts_mut(buffer, length) };
        out[..4].copy_from_slice(&event.id.to_le_bytes());
        out[4..8].copy_from_slice(&event.kind.to_le_bytes());
        out[8..12].copy_from_slice(&event.value.to_le_bytes());
        let text_len =
            u32::try_from(event.text.len()).expect("emit caps event text at MAX_EVENT_TEXT");
        out[12..16].copy_from_slice(&text_len.to_le_bytes());
        out[16..].copy_from_slice(event.text.as_bytes());
        q.pop_front();
        length
    })
}
// Compatibility for the original counter runner. New runners poll typed events.
#[no_mangle]
pub extern "C" fn dotnative_poll_click() -> u32 {
    if crate::bind_thread().is_err() {
        std::process::abort();
    }
    EVENTS.with(|q| {
        let mut q = q.borrow_mut();
        while let Some(e) = q.pop_front() {
            if e.kind == EVENT_CLICK {
                return e.id;
            }
        }
        0
    })
}
#[cfg(test)]
pub(crate) fn clear_for_test() {
    EVENTS.with(|q| q.borrow_mut().clear());
}
#[cfg(test)]
pub(crate) fn take_for_test() -> Option<(u32, u32, f32, String)> {
    EVENTS.with(|q| {
        q.borrow_mut()
            .pop_front()
            .map(|e| (e.id, e.kind, e.value, e.text))
    })
}

/// OS activation handoff; native runners call on the UI thread.
/// # Safety
/// Called on the UI thread. text points to length UTF-8 bytes for the duration of this call.
#[no_mangle]
pub unsafe extern "C" fn dotnative_open_activation(kind: u32, text: *const u8, length: usize) {
    if !matches!(kind, EVENT_OPEN_URI | EVENT_OPEN_NOTIFICATION) || crate::bind_thread().is_err() {
        return;
    }
    // SAFETY: `dotnative_open_activation`'s contract: `text` is readable for `length` bytes during the
    //         call; `borrow_bytes` rejects null and lengths above 16384, and the text is copied before returning.
    let Some(bytes) = (unsafe { crate::ffi::borrow_bytes(text, length, 16384) }) else {
        return;
    };
    if let Ok(value) = std::str::from_utf8(bytes) {
        emit(0, kind, 0., value.to_owned());
    }
}
