//! Session-scoped plugin requests. Native callbacks borrow request bytes only
//! during dispatch; replies are copied into a bounded, thread-safe queue.
use std::{
    collections::{HashMap, VecDeque},
    ffi::c_void,
    sync::{Mutex, MutexGuard, OnceLock},
};
const LIMIT: usize = 1024 * 1024;
/// Host (native to managed) queue bounds: entries and total bytes.
const HOST_ENTRIES: usize = 256;
const HOST_BYTES: usize = 16 * 1024 * 1024;
type Handler = unsafe extern "C" fn(*const u8, usize);
/// Answers one synchronous host call: `reply` is `[call id u64][status u32][value]`, borrowed for the call.
pub type HostReply = unsafe extern "C" fn(*mut c_void, *const u8, usize);
/// Managed handler of synchronous host calls. Must invoke `reply` exactly once before returning.
pub type HostHandler = unsafe extern "C" fn(*const u8, usize, HostReply, *mut c_void);
#[derive(Default)]
struct State {
    handlers: HashMap<u32, Handler>,
    pending: HashMap<u64, u32>,
    replies: VecDeque<Vec<u8>>,
    bytes: usize,
    host: VecDeque<Vec<u8>>,
    host_bytes: usize,
    host_handler: Option<HostHandler>,
}
fn state() -> &'static Mutex<State> {
    static STATE: OnceLock<Mutex<State>> = OnceLock::new();
    STATE.get_or_init(|| Mutex::new(State::default()))
}
/// A panic while the lock was held must not wedge every later plugin call.
fn lock() -> MutexGuard<'static, State> {
    state()
        .lock()
        .unwrap_or_else(std::sync::PoisonError::into_inner)
}

#[cfg(target_os = "android")]
pub(crate) fn detach() {
    dotnative_plugins_reset();
    let mut s = lock();
    s.handlers.clear();
    s.host_handler = None;
}

#[no_mangle]
pub extern "C" fn dotnative_register_channel(id: u32, callback: Option<Handler>) -> i32 {
    // Android registers on the main thread, which need not be the one that owns the session.
    let wrong_thread = !cfg!(target_os = "android") && crate::bind_thread().is_err();
    if wrong_thread || id == 0 {
        return -1;
    }
    let Some(callback) = callback else {
        return -1;
    };
    let mut s = lock();
    if s.handlers.contains_key(&id) || s.handlers.len() >= 256 {
        return -1;
    }
    s.handlers.insert(id, callback);
    0
}

pub(crate) fn send(bytes: &[u8]) -> i32 {
    // Kind 4 carries a 4-byte status after the 16-byte header.
    if crate::bind_thread().is_err() || bytes.len() < 16 || bytes.len() > LIMIT + 20 {
        return -1;
    }
    let id = u64::from_le_bytes(bytes[..8].try_into().expect("length checked above"));
    let channel = u32::from_le_bytes(bytes[8..12].try_into().expect("length checked above"));
    let kind = u32::from_le_bytes(bytes[12..16].try_into().expect("length checked above"));
    if id == 0 || !matches!(kind, 1 | 2 | 4) || (kind == 2 && bytes.len() != 16) {
        return -1;
    }
    if kind == 4 {
        // C# reply to an async host call: `[id][channel][4][status u32 <= 2][value]`. No bookkeeping;
        // the channel's handler owns the call id space (allocated by the native SDK).
        if bytes.len() < 21
            || u32::from_le_bytes(bytes[16..20].try_into().expect("length checked above")) > 2
        {
            return -1;
        }
        let callback = lock().handlers.get(&channel).copied();
        if let Some(callback) = callback {
            // SAFETY: `callback` was registered through `dotnative_register_channel`, whose contract keeps it
            //         valid until process exit; `bytes` is a live slice for the whole call and the callback
            //         may not retain it. The state lock was released above, so a re-entrant call cannot deadlock.
            unsafe { callback(bytes.as_ptr(), bytes.len()) };
        }
        return 0;
    }
    if bytes.len() > LIMIT + 16 {
        return -1;
    }
    let callback = {
        let mut s = lock();
        if kind == 1 {
            if s.pending.contains_key(&id) || s.pending.len() + s.replies.len() >= 256 {
                return -1;
            }
            s.pending.insert(id, channel);
        } else {
            if s.pending.get(&id) != Some(&channel) {
                return 0;
            }
            s.pending.remove(&id);
        }
        s.handlers.get(&channel).copied()
    };
    if let Some(callback) = callback {
        // SAFETY: `callback` was registered through `dotnative_register_channel`, whose contract keeps it
        //         valid until process exit; `bytes` is a live slice for the whole call and the callback
        //         may not retain it. The state lock was released above, so a re-entrant call cannot deadlock.
        unsafe { callback(bytes.as_ptr(), bytes.len()) };
    } else if kind == 1 {
        reply(&failure(
            id,
            "missing_plugin",
            "Plugin channel is not registered on this platform.",
        ));
    }
    0
}
fn string(out: &mut Vec<u8>, value: &str) {
    out.push(4);
    let len = u32::try_from(value.len()).expect("plugin reply strings are short literals");
    out.extend_from_slice(&len.to_le_bytes());
    out.extend_from_slice(value.as_bytes());
}
fn failure(id: u64, code: &str, message: &str) -> Vec<u8> {
    let mut out = id.to_le_bytes().to_vec();
    out.extend_from_slice(&1u32.to_le_bytes());
    out.push(6);
    out.extend_from_slice(&2u32.to_le_bytes());
    string(&mut out, "code");
    string(&mut out, code);
    string(&mut out, "message");
    string(&mut out, message);
    out
}
fn reply(bytes: &[u8]) -> i32 {
    if bytes.len() < 13 || bytes.len() > LIMIT + 12 {
        return -1;
    }
    let id = u64::from_le_bytes(bytes[..8].try_into().expect("length checked above"));
    let status = u32::from_le_bytes(bytes[8..12].try_into().expect("length checked above"));
    if status > 2 {
        return -1;
    }
    let mut s = lock();
    if !s.pending.contains_key(&id) {
        return 1;
    }
    // Reserve space for error replies so pressure never leaves a caller waiting forever.
    let overloaded = s.bytes + bytes.len() > 15 * LIMIT;
    let owned = if overloaded {
        failure(id, "busy", "Plugin reply queue is full.")
    } else {
        bytes.to_vec()
    };
    s.pending.remove(&id);
    s.bytes += owned.len();
    s.replies.push_back(owned);
    if overloaded {
        2
    } else {
        0
    }
}

/// End the session on the UI thread. Registration survives, resources do not.
#[no_mangle]
pub extern "C" fn dotnative_plugins_reset() -> i32 {
    if crate::bind_thread().is_err() {
        return -1;
    }
    let callbacks = {
        let mut s = lock();
        s.pending.clear();
        s.replies.clear();
        s.bytes = 0;
        s.host.clear();
        s.host_bytes = 0;
        s.handlers
            .iter()
            .map(|(&id, &handler)| (id, handler))
            .collect::<Vec<_>>()
    };
    for (id, handler) in callbacks {
        let mut bytes = [0u8; 16];
        bytes[8..12].copy_from_slice(&id.to_le_bytes());
        bytes[12..].copy_from_slice(&3u32.to_le_bytes());
        // SAFETY: `handler` was registered through `dotnative_register_channel` (valid until process
        //         exit) and `bytes` is a live 16-byte array that outlives the call.
        unsafe { handler(bytes.as_ptr(), bytes.len()) };
    }
    0
}
/// # Safety
/// `bytes` must point to `len` readable bytes for this call. No pointer is retained.
#[no_mangle]
pub unsafe extern "C" fn dotnative_send_plugin(bytes: *const u8, len: usize) -> i32 {
    // SAFETY: `dotnative_send_plugin` is `unsafe extern "C"`: its caller guarantees `bytes` is null or
    //         readable for `len` bytes, which is `borrow_bytes`' only requirement; the result is not kept.
    match unsafe { crate::ffi::borrow_bytes(bytes, len, LIMIT + 20) } {
        Some(bytes) if bytes.len() >= 16 => send(bytes),
        _ => -1,
    }
}
/// # Safety
/// `bytes` must point to `len` readable bytes. May be called off the UI thread.
#[no_mangle]
pub unsafe extern "C" fn dotnative_plugin_reply(bytes: *const u8, len: usize) -> i32 {
    // SAFETY: `dotnative_plugin_reply` is `unsafe extern "C"`: its caller guarantees `bytes` is null or
    //         readable for `len` bytes, which is `borrow_bytes`' only requirement; the result is not kept.
    match unsafe { crate::ffi::borrow_bytes(bytes, len, LIMIT + 12) } {
        Some(bytes) if bytes.len() >= 13 => reply(bytes),
        _ => -1,
    }
}
/// Pops the front of one queue when the caller's buffer holds it; always returns the required length.
///
/// # Safety
/// Non-null `buffer` points to `capacity` writable bytes.
unsafe fn poll_queue(
    buffer: *mut u8,
    capacity: usize,
    queue: fn(&mut State) -> (&mut VecDeque<Vec<u8>>, &mut usize),
) -> usize {
    let mut s = lock();
    let (items, bytes) = queue(&mut s);
    let Some(front) = items.front() else {
        return 0;
    };
    // SAFETY: the caller guarantees a non-null `buffer` is writable for `capacity` bytes; `write_out`
    //         copies only when `capacity` covers the item and never for null.
    let size = unsafe { crate::ffi::write_out(buffer, capacity, front) };
    if capacity < size || buffer.is_null() {
        return size;
    }
    items.pop_front();
    *bytes -= size;
    size
}
/// # Safety
/// Non-null `buffer` points to `capacity` writable bytes. Insufficient capacity
/// returns required length without consuming a reply.
#[no_mangle]
pub unsafe extern "C" fn dotnative_poll_plugin(buffer: *mut u8, capacity: usize) -> usize {
    // SAFETY: forwarded unchanged from this function's own contract.
    unsafe { poll_queue(buffer, capacity, |s| (&mut s.replies, &mut s.bytes)) }
}

fn host_post(bytes: &[u8]) -> i32 {
    if bytes.len() < 16 || bytes.len() > LIMIT + 16 {
        return -1;
    }
    let id = u64::from_le_bytes(bytes[..8].try_into().expect("length checked above"));
    let kind = u32::from_le_bytes(bytes[12..16].try_into().expect("length checked above"));
    if id == 0 || !matches!(kind, 1 | 2) || (kind == 2 && bytes.len() != 16) {
        return -1;
    }
    let mut s = lock();
    if s.host.len() >= HOST_ENTRIES || s.host_bytes + bytes.len() > HOST_BYTES {
        return 2;
    }
    s.host_bytes += bytes.len();
    s.host.push_back(bytes.to_vec());
    0
}
/// Native to managed async host call: `[call id u64 != 0][channel u32][kind u32 1|2][payload <= 1 MiB]`
/// (kind 2 = cancel, no payload). Copied into a bounded queue (256 entries / 16 MiB).
/// Any thread. 0 = queued, -1 = invalid, 2 = queue full.
///
/// # Safety
/// `request` must point to `length` readable bytes for this call. No pointer is retained.
#[no_mangle]
pub unsafe extern "C" fn dotnative_host_post(request: *const u8, length: usize) -> i32 {
    // SAFETY: `dotnative_host_post` is `unsafe extern "C"`: its caller guarantees `request` is null or
    //         readable for `length` bytes, which is `borrow_bytes`' only requirement; the result is not kept.
    match unsafe { crate::ffi::borrow_bytes(request, length, LIMIT + 16) } {
        Some(bytes) => host_post(bytes),
        None => -1,
    }
}
/// Pops one queued host request; same contract as [`dotnative_poll_plugin`]. Any thread (the
/// managed side calls it on the UI thread).
///
/// # Safety
/// Non-null `buffer` points to `capacity` writable bytes. Insufficient capacity
/// returns required length without consuming the request.
#[no_mangle]
pub unsafe extern "C" fn dotnative_poll_host(buffer: *mut u8, capacity: usize) -> usize {
    // SAFETY: forwarded unchanged from this function's own contract.
    unsafe { poll_queue(buffer, capacity, |s| (&mut s.host, &mut s.host_bytes)) }
}
/// Registers (or with null clears) the managed handler of synchronous host calls. The handler must
/// stay valid until it is cleared or the process exits. Always 0.
#[no_mangle]
pub extern "C" fn dotnative_register_host(handler: Option<HostHandler>) -> i32 {
    lock().host_handler = handler;
    0
}
/// Synchronous native to managed call on the calling thread (any thread).
/// `request` is `[call id u64 != 0][channel u32][kind u32 = 1][payload]`; `reply` receives
/// `[call id u64][status u32][value]`.
///
/// 0: `reply` was invoked exactly once before returning (inline when a handler is registered, else
/// after the preview host answered). 1: no host (`reply` not invoked). 3: preview round trip timed out
/// (`reply` not invoked). -1: invalid request. No lock is held while the handler runs, so the call is
/// re-entrant in both directions.
///
/// # Safety
/// `request` must point to `length` readable bytes for this call; `reply` must be callable with
/// `context` for the duration of the call. No pointer is retained.
#[no_mangle]
pub unsafe extern "C" fn dotnative_host_invoke(
    request: *const u8,
    length: usize,
    reply: Option<HostReply>,
    context: *mut c_void,
) -> i32 {
    let Some(reply) = reply else {
        return -1;
    };
    // SAFETY: `dotnative_host_invoke` is `unsafe extern "C"`: its caller guarantees `request` is null or
    //         readable for `length` bytes, which is `borrow_bytes`' only requirement.
    let Some(bytes) = (unsafe { crate::ffi::borrow_bytes(request, length, LIMIT + 16) }) else {
        return -1;
    };
    if bytes.len() < 16
        || u64::from_le_bytes(bytes[..8].try_into().expect("length checked above")) == 0
        || u32::from_le_bytes(bytes[12..16].try_into().expect("length checked above")) != 1
    {
        return -1;
    }
    let handler = lock().host_handler;
    if let Some(handler) = handler {
        // SAFETY: `handler` was registered through `dotnative_register_host` and stays valid until cleared;
        //         `bytes` is a live slice for the whole call, `reply`/`context` are the caller's pair. The
        //         state lock was released above, so re-entrant plugin calls cannot deadlock.
        unsafe { handler(bytes.as_ptr(), bytes.len(), reply, context) };
        return 0;
    }
    #[cfg(feature = "dev-host")]
    {
        match crate::dev_host::invoke_sync(bytes) {
            Ok(answer) => {
                // SAFETY: `reply`/`context` are the caller's pair, valid for this call; `answer` is a live
                //         vector for the call and the callee copies before returning.
                unsafe { reply(context, answer.as_ptr(), answer.len()) };
                0
            }
            Err(status) => status,
        }
    }
    #[cfg(not(feature = "dev-host"))]
    {
        1
    }
}

/// Plugin state is process-global: every test that touches it (here and in the preview host) holds this.
#[cfg(test)]
pub(crate) static TEST_SERIAL: Mutex<()> = Mutex::new(());

#[cfg(test)]
#[allow(
    clippy::unwrap_used,
    clippy::cast_possible_truncation,
    clippy::cast_possible_wrap,
    clippy::cast_sign_loss
)]
mod tests {
    use super::*;
    fn serial() -> MutexGuard<'static, ()> {
        TEST_SERIAL
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
    }
    fn request(id: u64, channel: u32, kind: u32, payload: &[u8]) -> Vec<u8> {
        let mut bytes = id.to_le_bytes().to_vec();
        bytes.extend_from_slice(&channel.to_le_bytes());
        bytes.extend_from_slice(&kind.to_le_bytes());
        bytes.extend_from_slice(payload);
        bytes
    }
    fn post(bytes: &[u8]) -> i32 {
        // SAFETY: `bytes` is a live slice, the length passed.
        unsafe { dotnative_host_post(bytes.as_ptr(), bytes.len()) }
    }
    fn poll() -> Option<Vec<u8>> {
        // SAFETY: Size probe (null buffer, capacity 0): nothing is read or written.
        let size = unsafe { dotnative_poll_host(std::ptr::null_mut(), 0) };
        if size == 0 {
            return None;
        }
        let mut out = vec![0u8; size];
        // SAFETY: `out` is a live vector of exactly `size` writable bytes.
        assert_eq!(unsafe { dotnative_poll_host(out.as_mut_ptr(), size) }, size);
        Some(out)
    }
    unsafe extern "C" fn collect(context: *mut c_void, reply: *const u8, length: usize) {
        // SAFETY: Tests pass `&mut Vec<Vec<u8>>` as context; `reply` is valid for `length` bytes.
        let (all, bytes) = unsafe {
            (
                &mut *context.cast::<Vec<Vec<u8>>>(),
                std::slice::from_raw_parts(reply, length),
            )
        };
        all.push(bytes.to_vec());
    }
    fn invoke(bytes: &[u8], replies: &mut Vec<Vec<u8>>) -> i32 {
        // SAFETY: `bytes` is a live slice; `replies` outlives the synchronous call and `collect` matches its type.
        unsafe {
            dotnative_host_invoke(
                bytes.as_ptr(),
                bytes.len(),
                Some(collect),
                std::ptr::from_mut(replies).cast(),
            )
        }
    }
    /// Replies `[id][0][request channel byte]`; call id 1 first calls the host again with id 2 (re-entrancy)
    /// and delivers a kind 4 message to channel 9101 from inside the handler.
    unsafe extern "C" fn echo_host(
        incoming: *const u8,
        length: usize,
        reply: HostReply,
        context: *mut c_void,
    ) {
        // SAFETY: The core passes `request` valid for `length` bytes for this call.
        let bytes = unsafe { std::slice::from_raw_parts(incoming, length) }.to_vec();
        if bytes[..8] == 1u64.to_le_bytes() {
            let mut inner = Vec::new();
            assert_eq!(invoke(&request(2, 7, 1, &[]), &mut inner), 0);
            assert_eq!(inner.len(), 1);
            assert_eq!(send(&request(5, 9101, 4, &[0, 0, 0, 0, 1])), 0);
        }
        let mut out = bytes[..8].to_vec();
        out.extend_from_slice(&0u32.to_le_bytes());
        out.push(bytes[8]);
        // SAFETY: `reply`/`context` are the pair the core handed over, valid for this call.
        unsafe { reply(context, out.as_ptr(), out.len()) };
    }
    static RECEIVED: Mutex<Vec<Vec<u8>>> = Mutex::new(Vec::new());
    unsafe extern "C" fn record(bytes: *const u8, length: usize) {
        // SAFETY: The core passes `bytes` valid for `length` bytes during dispatch.
        let bytes = unsafe { std::slice::from_raw_parts(bytes, length) };
        RECEIVED.lock().unwrap().push(bytes.to_vec());
    }
    #[test]
    fn host_exports_reject_bad_pointers_and_lengths() {
        let _serial = serial();
        let dangling = std::ptr::NonNull::<u8>::dangling().as_ptr();
        let short = [0u8; 15];
        // SAFETY: Every length that reaches a read is backed by a live array (`short`); null, empty
        //         and oversized inputs are rejected by `borrow_bytes` before any read.
        unsafe {
            assert_eq!(dotnative_host_post(std::ptr::null(), 16), -1);
            assert_eq!(dotnative_host_post(dangling, 0), -1);
            assert_eq!(dotnative_host_post(short.as_ptr(), 15), -1);
            assert_eq!(dotnative_host_post(dangling, LIMIT + 17), -1);
            assert_eq!(dotnative_host_post(dangling, usize::MAX), -1);
            assert_eq!(
                dotnative_host_invoke(std::ptr::null(), 16, Some(collect), std::ptr::null_mut()),
                -1
            );
            assert_eq!(
                dotnative_host_invoke(dangling, LIMIT + 17, Some(collect), std::ptr::null_mut()),
                -1
            );
            assert_eq!(
                dotnative_host_invoke(short.as_ptr(), 15, Some(collect), std::ptr::null_mut()),
                -1
            );
        }
        let mut replies = Vec::new();
        let good = request(3, 7, 1, &[1]);
        assert_eq!(
            // SAFETY: `good` is a live slice; a missing reply function is rejected before use.
            unsafe { dotnative_host_invoke(good.as_ptr(), good.len(), None, std::ptr::null_mut()) },
            -1
        );
        assert_eq!(invoke(&request(0, 7, 1, &[1]), &mut replies), -1);
        assert_eq!(invoke(&request(3, 7, 2, &[]), &mut replies), -1);
        assert_eq!(invoke(&request(3, 7, 4, &[1]), &mut replies), -1);
        assert_eq!(post(&request(0, 7, 1, &[1])), -1);
        assert_eq!(post(&request(3, 7, 3, &[])), -1);
        assert_eq!(post(&request(3, 7, 2, &[1])), -1);
        assert_eq!(post(&request(3, 7, 1, &vec![0; LIMIT + 1])), -1);
        assert!(replies.is_empty());
        assert!(poll().is_none());
    }

    #[test]
    fn host_requests_round_trip_probe_and_respect_both_limits() {
        let _serial = serial();
        *lock() = State::default();
        assert!(poll().is_none());
        let first = request(1, 7, 1, b"payload");
        let cancel = request(1, 7, 2, &[]);
        assert_eq!(post(&first), 0);
        assert_eq!(post(&cancel), 0);
        let mut small = [0u8; 4];
        assert_eq!(
            // SAFETY: `small` is a live 4-byte array, the capacity passed; the request does not fit.
            unsafe { dotnative_poll_host(small.as_mut_ptr(), small.len()) },
            first.len()
        );
        assert_eq!(poll().unwrap(), first);
        assert_eq!(poll().unwrap(), cancel);
        assert!(poll().is_none());
        assert_eq!(lock().host_bytes, 0);
        for id in 1..=256u64 {
            assert_eq!(post(&request(id, 7, 1, &[1])), 0);
        }
        assert_eq!(post(&request(999, 7, 1, &[1])), 2);
        // Reset drops queued host requests, then the queue accepts again.
        assert_eq!(dotnative_plugins_reset(), 0);
        assert!(poll().is_none());
        assert_eq!(lock().host_bytes, 0);
        let big = request(1, 7, 1, &vec![0; LIMIT]);
        for _ in 0..15 {
            assert_eq!(post(&big), 0);
        }
        assert_eq!(post(&big), 2);
        assert_eq!(post(&request(2, 7, 1, &[1])), 0);
        assert_eq!(dotnative_plugins_reset(), 0);
        *lock() = State::default();
    }

    #[test]
    fn kind_four_reaches_the_channel_handler_without_bookkeeping() {
        let _serial = serial();
        *lock() = State::default();
        RECEIVED.lock().unwrap().clear();
        assert_eq!(dotnative_register_channel(9001, Some(record)), 0);
        let message = request(77, 9001, 4, &[[2, 0, 0, 0].as_slice(), &[5]].concat());
        assert_eq!(send(&message), 0);
        assert_eq!(
            RECEIVED.lock().unwrap().as_slice(),
            std::slice::from_ref(&message)
        );
        assert!(lock().pending.is_empty());
        // Too short, bad status, bad id or oversized.
        assert_eq!(send(&request(77, 9001, 4, &[0, 0, 0, 0])), -1);
        assert_eq!(send(&request(77, 9001, 4, &[3, 0, 0, 0, 5])), -1);
        assert_eq!(send(&request(0, 9001, 4, &[0, 0, 0, 0, 5])), -1);
        assert_eq!(send(&request(77, 9001, 4, &vec![0; LIMIT + 5])), -1);
        assert_eq!(RECEIVED.lock().unwrap().len(), 1);
        // Unregistered channel: silently fine, and no failure reply is queued.
        assert_eq!(send(&request(78, 9002, 4, &[0, 0, 0, 0, 5])), 0);
        assert!(lock().replies.is_empty());
        // Kind 4 of the maximum size is accepted.
        let max = request(79, 9001, 4, &[&[0, 0, 0, 0][..], &vec![0; LIMIT]].concat());
        assert_eq!(send(&max), 0);
        *lock() = State::default();
        RECEIVED.lock().unwrap().clear();
    }

    #[test]
    fn host_invoke_runs_the_registered_handler_inline_and_re_entrantly() {
        let _serial = serial();
        *lock() = State::default();
        RECEIVED.lock().unwrap().clear();
        assert_eq!(dotnative_register_channel(9101, Some(record)), 0);
        assert_eq!(dotnative_register_host(Some(echo_host)), 0);
        let mut replies = Vec::new();
        assert_eq!(invoke(&request(1, 5, 1, &[9]), &mut replies), 0);
        // The nested call (id 2) answered first, then the outer one; the kind 4 sent from inside arrived.
        assert_eq!(replies.len(), 1);
        assert_eq!(&replies[0][..8], 1u64.to_le_bytes());
        assert_eq!(replies[0][12], 5);
        assert_eq!(RECEIVED.lock().unwrap().len(), 1);
        assert_eq!(dotnative_register_host(None), 0);
        let mut none = Vec::new();
        assert_eq!(invoke(&request(1, 5, 1, &[9]), &mut none), 1);
        *lock() = State::default();
        RECEIVED.lock().unwrap().clear();
    }

    #[test]
    fn reset_keeps_the_host_handler() {
        let _serial = serial();
        *lock() = State::default();
        assert_eq!(dotnative_register_host(Some(echo_host)), 0);
        assert_eq!(dotnative_plugins_reset(), 0);
        let mut replies = Vec::new();
        assert_eq!(invoke(&request(3, 5, 1, &[1]), &mut replies), 0);
        assert_eq!(replies.len(), 1);
        *lock() = State::default();
    }
    #[test]
    fn exports_reject_bad_pointers_and_lengths_without_reading() {
        let _serial = serial();
        let dangling = std::ptr::NonNull::<u8>::dangling().as_ptr();
        // Lengths that pass the size cap must be backed by real memory: building a slice
        // over a dangling pointer is undefined behaviour even if it is never read.
        let short = [0u8; 15];
        // SAFETY: Every length that reaches a read is backed by a live array (`short`); null, empty
        //         and oversized inputs are rejected by `borrow_bytes` before any read.
        unsafe {
            assert_eq!(dotnative_send_plugin(std::ptr::null(), 16), -1);
            assert_eq!(dotnative_send_plugin(dangling, 0), -1);
            assert_eq!(dotnative_send_plugin(short.as_ptr(), 15), -1);
            assert_eq!(dotnative_send_plugin(dangling, LIMIT + 21), -1);
            assert_eq!(dotnative_plugin_reply(std::ptr::null(), 13), -1);
            assert_eq!(dotnative_plugin_reply(dangling, 0), -1);
            assert_eq!(dotnative_plugin_reply(short.as_ptr(), 12), -1);
            assert_eq!(dotnative_plugin_reply(dangling, LIMIT + 13), -1);
            assert_eq!(dotnative_plugin_reply(dangling, usize::MAX), -1);
        }
    }

    #[test]
    fn a_poisoned_mutex_still_answers() {
        let _serial = serial();
        let poisoner = std::thread::spawn(|| {
            let _guard = state().lock().unwrap();
            panic!("poison the plugin state");
        });
        assert!(poisoner.join().is_err());
        assert!(state().is_poisoned());
        let mut unknown = 424242u64.to_le_bytes().to_vec();
        unknown.extend_from_slice(&[0; 5]);
        // SAFETY: `unknown` is a live 13-byte vector, the length passed.
        assert_eq!(unsafe { dotnative_plugin_reply(unknown.as_ptr(), 13) }, 1);
        // SAFETY: A null buffer with capacity 0 is the documented size probe; nothing is written.
        let _ = unsafe { dotnative_poll_plugin(std::ptr::null_mut(), 0) };
    }

    #[test]
    fn replies_are_copied_bounded_and_polled_without_consuming_on_probe() {
        let _serial = serial();
        {
            let mut state = lock();
            *state = State::default();
            state.pending.insert(7, 42);
        }
        let mut bytes = 7u64.to_le_bytes().to_vec();
        bytes.extend_from_slice(&0u32.to_le_bytes());
        bytes.push(0);
        assert_eq!(reply(&bytes), 0);
        bytes[12] = 2; // Caller-owned memory is never retained.
        assert_eq!(reply(&bytes), 1); // Exactly one terminal reply.
        assert_eq!(
            // SAFETY: Size probe (null buffer, capacity 0): nothing is read or written.
            unsafe { dotnative_poll_plugin(std::ptr::null_mut(), 0) },
            13
        );
        let mut small = [0u8; 2];
        assert_eq!(
            // SAFETY: `small` is a live 2-byte array, the capacity passed; the reply does not fit, so nothing is written.
            unsafe { dotnative_poll_plugin(small.as_mut_ptr(), small.len()) },
            13
        );
        let mut output = [0u8; 13];
        assert_eq!(
            // SAFETY: `output` is a live 13-byte array, the capacity passed.
            unsafe { dotnative_poll_plugin(output.as_mut_ptr(), output.len()) },
            13
        );
        assert_eq!(output[12], 0);
        // SAFETY: Size probe (null buffer, capacity 0): nothing is read or written.
        assert_eq!(unsafe { dotnative_poll_plugin(std::ptr::null_mut(), 0) }, 0);
        assert_eq!(reply(&[0; 12]), -1);
        // SAFETY: A null pointer is rejected by `borrow_bytes` before any read.
        assert_eq!(unsafe { dotnative_send_plugin(std::ptr::null(), 16) }, -1);
        {
            let mut state = lock();
            state.pending.insert(8, 42);
            state.bytes = 15 * LIMIT;
        }
        bytes[..8].copy_from_slice(&8u64.to_le_bytes());
        assert_eq!(reply(&bytes), 2);
        let mut state = lock();
        let failure = state.replies.front().unwrap();
        assert_eq!(u32::from_le_bytes(failure[8..12].try_into().unwrap()), 1);
        assert!(state.bytes < 16 * LIMIT);
        *state = State::default();
    }
}
