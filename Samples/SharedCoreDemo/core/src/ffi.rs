//! See cove.h for pointer and lifetime contracts.
use super::*;
use std::ffi::c_void;
use std::panic::{AssertUnwindSafe, catch_unwind};

const INTERNAL: i32 = 6;

// A panic must never unwind through the C caller. A poisoned store remains
// unusable for commands but can still be unsubscribed and disposed.
fn boundary<T>(fallback: T, op: impl FnOnce() -> T) -> T {
    match catch_unwind(AssertUnwindSafe(op)) {
        Ok(value) => value,
        Err(payload) => {
            // A custom panic payload can itself panic on drop.
            if !payload.is::<String>() && !payload.is::<&str>() {
                std::mem::forget(payload);
            }
            fallback
        }
    }
}

#[repr(C)]
pub struct Text {
    ptr: *const u8,
    len: usize,
}
impl From<&str> for Text {
    fn from(s: &str) -> Self {
        Self {
            ptr: s.as_ptr(),
            len: s.len(),
        }
    }
}
impl Text {
    unsafe fn as_str(&self) -> Result<&str, Error> {
        if self.len == 0 {
            return Ok("");
        }
        if self.ptr.is_null() || self.len > isize::MAX as usize {
            return Err(Error::InvalidInput);
        }
        std::str::from_utf8(unsafe { std::slice::from_raw_parts(self.ptr, self.len) })
            .map_err(|_| Error::InvalidInput)
    }
}
#[repr(C)]
pub struct Row {
    id: i32,
    unread: u32,
    name: Text,
    preview: Text,
}
#[repr(C)]
pub struct Line {
    body: Text,
    mine: u32,
}
#[repr(C)]
pub struct View {
    connection: Connection,
    selected: i32,
    title: Text,
    rows: *const Row,
    count: usize,
    lines: *const Line,
    length: usize,
    total: usize,
}
struct Snapshot {
    view: View,
    _strings: Vec<String>,
    _rows: Vec<Row>,
    _lines: Vec<Line>,
}
impl Snapshot {
    fn new(s: &State) -> Self {
        let mut strings = Vec::new();
        let mut copy = |body: &str| {
            strings.push(body.to_owned());
            strings.last().unwrap().as_str().into()
        };
        let rows: Vec<_> = s
            .visible()
            .map(|(i, c)| Row {
                id: i as i32,
                unread: c.unread,
                name: c.name.into(),
                preview: copy(
                    c.messages
                        .last()
                        .map_or("Start the conversation", |m| &m.body),
                ),
            })
            .collect();
        let chat = s.selected.map(|i| &s.chats[i]);
        let messages = chat.map_or(&[][..], |c| c.messages.as_slice());
        let lines: Vec<_> = messages[messages.len().saturating_sub(40)..]
            .iter()
            .map(|m| Line {
                body: copy(&m.body),
                mine: m.mine as u32,
            })
            .collect();
        let view = View {
            connection: s.connection,
            selected: s.selected.map_or(-1, |i| i as i32),
            title: chat.map_or("", |c| c.name).into(),
            rows: rows.as_ptr(),
            count: rows.len(),
            lines: lines.as_ptr(),
            length: lines.len(),
            total: s.message_count(),
        };
        Self {
            view,
            _strings: strings,
            _rows: rows,
            _lines: lines,
        }
    }
}
#[unsafe(no_mangle)]
pub extern "C" fn cove_abi_version() -> u32 {
    1
}
#[unsafe(no_mangle)]
pub extern "C" fn cove_start() -> *mut Core {
    boundary(std::ptr::null_mut(), || {
        Core::start().map_or(std::ptr::null_mut(), |c| Box::into_raw(Box::new(c)))
    })
}
#[unsafe(no_mangle)]
pub unsafe extern "C" fn cove_free(core: *mut Core) {
    boundary((), || {
        if !core.is_null() {
            drop(unsafe { Box::from_raw(core) })
        }
    })
}
type Callback = extern "C" fn(usize);
#[unsafe(no_mangle)]
pub extern "C" fn cove_observe(core: &Core, callback: Option<Callback>, token: usize) {
    boundary((), || {
        let observer = callback.map(|call| Box::new(move |_: &State, _| call(token)) as Observer);
        core.store
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .observer = observer;
    })
}
#[unsafe(no_mangle)]
pub extern "C" fn cove_snapshot(core: &Core, out: &mut *const View) -> *mut c_void {
    *out = std::ptr::null();
    boundary(std::ptr::null_mut(), || {
        let snapshot = Box::new(core.read(Snapshot::new));
        *out = &snapshot.view;
        Box::into_raw(snapshot).cast()
    })
}
#[unsafe(no_mangle)]
pub unsafe extern "C" fn cove_release(handle: *mut c_void) {
    boundary((), || {
        if !handle.is_null() {
            drop(unsafe { Box::from_raw(handle.cast::<Snapshot>()) })
        }
    })
}
fn status(result: Result<(), Error>) -> i32 {
    result.map_or_else(|e| e as i32, |_| 0)
}
#[unsafe(no_mangle)]
pub extern "C" fn cove_select(core: &Core, id: i32) -> i32 {
    boundary(INTERNAL, || {
        status(core.select((id != -1).then_some(id as usize)))
    })
}
#[unsafe(no_mangle)]
pub unsafe extern "C" fn cove_filter(core: &Core, query: Text) -> i32 {
    boundary(INTERNAL, || {
        status(unsafe { query.as_str() }.map(|q| core.filter(q)))
    })
}
#[unsafe(no_mangle)]
pub unsafe extern "C" fn cove_send(core: &Core, body: Text) -> i32 {
    boundary(INTERNAL, || {
        status(unsafe { body.as_str() }.and_then(|b| core.send(b)))
    })
}
#[unsafe(no_mangle)]
pub extern "C" fn cove_connection(core: &Core) -> Connection {
    boundary(Connection::Offline, || core.read(|s| s.connection))
}

// Drive the same receive path deterministically for the measurement harness.
#[unsafe(no_mangle)]
pub extern "C" fn cove_burst(core: &Core, count: u32) {
    boundary((), || {
        for _ in 0..count {
            let mut data = core.store.lock().unwrap();
            let i = data.state.receive();
            data.notify(Event::Incoming(i));
        }
    })
}

#[unsafe(no_mangle)]
pub extern "C" fn cove_probe(callback: Callback, count: u32) {
    boundary((), || {
        for _ in 0..count {
            callback(0)
        }
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn poisoned_store_fails_closed_at_ffi_boundary() {
        let core = Core::start().unwrap();
        let _ = catch_unwind(AssertUnwindSafe(|| {
            let _guard = core.store.lock().unwrap();
            panic!("poison");
        }));
        assert_eq!(cove_select(&core, 0), INTERNAL);
        assert_eq!(cove_connection(&core), Connection::Offline);
        let mut view = std::ptr::dangling::<View>();
        assert!(cove_snapshot(&core, &mut view).is_null());
        assert!(view.is_null());
        cove_observe(&core, None, 0);
    }
}
