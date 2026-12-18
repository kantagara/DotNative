//! Synchronous native-to-managed calls across the preview connection. The caller (any thread, possibly
//! the UI thread) sends envelope 11 and blocks until the network thread hands over the matching
//! envelope 103; nothing here touches the UI-thread session or its `incoming` queue.
use super::session::packet;
use std::{
    collections::HashMap,
    sync::{
        mpsc::{SyncSender, TrySendError},
        Condvar, Mutex, MutexGuard, OnceLock,
    },
    time::{Duration, Instant},
};

/// Longest a synchronous host call waits for the preview host.
pub(super) const TIMEOUT: Duration = Duration::from_secs(10);

struct Link {
    generation: u64,
    outgoing: SyncSender<Vec<u8>>,
    /// The hello has been written; envelope 11 must not overtake it.
    ready: bool,
}
enum Slot {
    Waiting,
    Reply(Vec<u8>),
    Closed,
}
#[derive(Default)]
struct Hub {
    generation: u64,
    link: Option<Link>,
    slots: HashMap<u64, Slot>,
}
fn hub() -> &'static (Mutex<Hub>, Condvar) {
    static HUB: OnceLock<(Mutex<Hub>, Condvar)> = OnceLock::new();
    HUB.get_or_init(|| (Mutex::new(Hub::default()), Condvar::new()))
}
fn lock() -> MutexGuard<'static, Hub> {
    hub()
        .0
        .lock()
        .unwrap_or_else(std::sync::PoisonError::into_inner)
}
fn close_waiters(hub: &mut Hub) {
    for slot in hub.slots.values_mut() {
        if matches!(slot, Slot::Waiting) {
            *slot = Slot::Closed;
        }
    }
    hub.link = None;
    wake_all();
}
fn wake_all() {
    hub().1.notify_all();
}

/// A new session starts: remember its outgoing sender for non-UI threads. Returns the generation the
/// session's network thread passes to [`close`].
pub(super) fn open(outgoing: SyncSender<Vec<u8>>) -> u64 {
    let mut hub = lock();
    close_waiters(&mut hub);
    hub.generation += 1;
    let generation = hub.generation;
    hub.link = Some(Link {
        generation,
        outgoing,
        ready: false,
    });
    generation
}
/// The session wrote its hello; synchronous calls may now be sent.
pub(super) fn mark_ready() {
    if let Some(link) = lock().link.as_mut() {
        link.ready = true;
    }
    wake_all();
}
/// The network thread of `generation` ended: wake its waiters and drop the sender, unless a newer
/// session replaced it.
pub(super) fn close(generation: u64) {
    let mut hub = lock();
    if hub
        .link
        .as_ref()
        .is_some_and(|l| l.generation == generation)
    {
        close_waiters(&mut hub);
    }
}
/// The session was stopped on the UI thread.
pub(super) fn close_current() {
    close_waiters(&mut lock());
}
/// Envelope 103 body `[call id u64][status u32][value]`: hand it to the waiter, on the network thread.
pub(super) fn deliver(body: Vec<u8>) {
    let Some(id) = body
        .get(..8)
        .map(|b| u64::from_le_bytes(b.try_into().expect("8 bytes")))
    else {
        return;
    };
    let mut hub = lock();
    if let Some(slot) = hub.slots.get_mut(&id) {
        if matches!(slot, Slot::Waiting) {
            *slot = Slot::Reply(body);
            wake_all();
        }
    }
}

/// Sends `request` (`[call id][channel][1][payload]`) as envelope 11 and waits for its reply.
/// `Err` carries the `dotnative_host_invoke` status: 1 no session or connection lost, 3 timed out,
/// -1 a call with this id is already in flight.
pub(crate) fn invoke(request: &[u8]) -> Result<Vec<u8>, i32> {
    invoke_within(request, TIMEOUT)
}
pub(super) fn invoke_within(request: &[u8], timeout: Duration) -> Result<Vec<u8>, i32> {
    let deadline = Instant::now() + timeout;
    let id = request
        .get(..8)
        .map(|b| u64::from_le_bytes(b.try_into().expect("8 bytes")))
        .ok_or(-1)?;
    let wake = &hub().1;
    let mut guard = lock();
    if guard.link.is_none() {
        return Err(1);
    }
    if guard.slots.contains_key(&id) {
        return Err(-1);
    }
    guard.slots.insert(id, Slot::Waiting);
    let outgoing = loop {
        match guard.slots.get(&id) {
            Some(Slot::Closed) => {
                guard.slots.remove(&id);
                return Err(1);
            }
            Some(_) => {}
            None => return Err(1),
        }
        if let Some(link) = guard.link.as_ref().filter(|l| l.ready) {
            break link.outgoing.clone();
        }
        let left = deadline.saturating_duration_since(Instant::now());
        if left.is_zero() {
            guard.slots.remove(&id);
            return Err(3);
        }
        guard = wake
            .wait_timeout(guard, left)
            .unwrap_or_else(std::sync::PoisonError::into_inner)
            .0;
    };
    drop(guard);
    let mut bytes = packet(11, request);
    loop {
        match outgoing.try_send(bytes) {
            Ok(()) => break,
            Err(TrySendError::Full(back)) => {
                if Instant::now() >= deadline {
                    lock().slots.remove(&id);
                    return Err(3);
                }
                bytes = back;
                std::thread::sleep(Duration::from_millis(2));
            }
            Err(TrySendError::Disconnected(_)) => {
                lock().slots.remove(&id);
                return Err(1);
            }
        }
    }
    let mut guard = lock();
    loop {
        match guard.slots.remove(&id) {
            Some(Slot::Reply(reply)) => return Ok(reply),
            Some(Slot::Closed) | None => return Err(1),
            Some(Slot::Waiting) => {
                guard.slots.insert(id, Slot::Waiting);
            }
        }
        let left = deadline.saturating_duration_since(Instant::now());
        if left.is_zero() {
            guard.slots.remove(&id);
            return Err(3);
        }
        guard = wake
            .wait_timeout(guard, left)
            .unwrap_or_else(std::sync::PoisonError::into_inner)
            .0;
    }
}

#[cfg(test)]
#[allow(clippy::unwrap_used)]
mod tests {
    use super::*;
    use std::sync::mpsc;

    fn serial() -> MutexGuard<'static, ()> {
        crate::plugins::TEST_SERIAL
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner)
    }
    fn request(id: u64) -> Vec<u8> {
        let mut bytes = id.to_le_bytes().to_vec();
        bytes.extend_from_slice(&7u32.to_le_bytes());
        bytes.extend_from_slice(&1u32.to_le_bytes());
        bytes.push(1);
        bytes
    }
    fn answer(id: u64) -> Vec<u8> {
        let mut bytes = id.to_le_bytes().to_vec();
        bytes.extend_from_slice(&0u32.to_le_bytes());
        bytes.push(42);
        bytes
    }

    #[test]
    fn without_a_session_there_is_no_host() {
        let _serial = serial();
        close_current();
        assert_eq!(invoke(&request(1)), Err(1));
    }

    #[test]
    fn a_reply_reaches_the_blocked_caller_after_the_hello_is_written() {
        let _serial = serial();
        let (tx, rx) = mpsc::sync_channel(4);
        let _generation = open(tx);
        let caller = std::thread::spawn(|| invoke(&request(5)));
        // Not ready yet: nothing may be sent ahead of the hello.
        assert!(rx.recv_timeout(Duration::from_millis(100)).is_err());
        mark_ready();
        assert_eq!(
            rx.recv_timeout(Duration::from_secs(5)).unwrap(),
            packet(11, &request(5))
        );
        deliver(answer(6)); // Unknown call id: ignored.
        deliver(answer(5));
        assert_eq!(caller.join().unwrap(), Ok(answer(5)));
        assert!(lock().slots.is_empty());
        close_current();
    }

    #[test]
    fn the_end_to_end_export_blocks_until_envelope_103() {
        let _serial = serial();
        let (tx, rx) = mpsc::sync_channel(4);
        open(tx);
        mark_ready();
        let caller = std::thread::spawn(|| {
            let bytes = request(9);
            let mut replies: Vec<Vec<u8>> = Vec::new();
            unsafe extern "C" fn collect(
                context: *mut std::ffi::c_void,
                reply: *const u8,
                length: usize,
            ) {
                // SAFETY: `context` is the `&mut Vec<Vec<u8>>` below; `reply` is valid for `length` bytes.
                let (all, reply) = unsafe {
                    (
                        &mut *context.cast::<Vec<Vec<u8>>>(),
                        std::slice::from_raw_parts(reply, length),
                    )
                };
                all.push(reply.to_vec());
            }
            // SAFETY: `bytes` is a live slice and `replies` outlives the synchronous call.
            let status = unsafe {
                crate::plugins::dotnative_host_invoke(
                    bytes.as_ptr(),
                    bytes.len(),
                    Some(collect),
                    std::ptr::from_mut(&mut replies).cast(),
                )
            };
            (status, replies)
        });
        rx.recv_timeout(Duration::from_secs(5)).unwrap();
        deliver(answer(9));
        assert_eq!(caller.join().unwrap(), (0, vec![answer(9)]));
        close_current();
    }

    #[test]
    fn calls_time_out_and_late_or_duplicate_replies_are_harmless() {
        let _serial = serial();
        let (tx, rx) = mpsc::sync_channel(4);
        open(tx);
        mark_ready();
        assert_eq!(
            invoke_within(&request(2), Duration::from_millis(50)),
            Err(3)
        );
        assert!(rx.try_recv().is_ok());
        deliver(answer(2));
        assert!(lock().slots.is_empty());
        // A second call with the same id while the first waits is rejected.
        let first = std::thread::spawn(|| invoke_within(&request(3), Duration::from_millis(300)));
        std::thread::sleep(Duration::from_millis(50));
        assert_eq!(
            invoke_within(&request(3), Duration::from_millis(50)),
            Err(-1)
        );
        assert_eq!(first.join().unwrap(), Err(3));
        close_current();
    }

    #[test]
    fn closing_the_session_wakes_every_waiter() {
        let _serial = serial();
        let (tx, _rx) = mpsc::sync_channel(8);
        let generation = open(tx);
        mark_ready();
        let waiters: Vec<_> = (10..14u64)
            .map(|id| std::thread::spawn(move || invoke(&request(id))))
            .collect();
        std::thread::sleep(Duration::from_millis(100));
        // A stale generation (an older network thread ending) must not touch the live link.
        close(generation + 1);
        assert!(lock().link.is_some());
        close(generation);
        for waiter in waiters {
            assert_eq!(waiter.join().unwrap(), Err(1));
        }
        assert!(lock().slots.is_empty());
        assert_eq!(invoke(&request(20)), Err(1));
    }

    #[test]
    fn a_disconnected_writer_fails_the_call() {
        let _serial = serial();
        let (tx, rx) = mpsc::sync_channel(1);
        open(tx);
        mark_ready();
        drop(rx);
        assert_eq!(invoke(&request(30)), Err(1));
        close_current();
    }
}
