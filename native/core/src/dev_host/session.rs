//! The one preview session of this process: its queues and the pending frame
//! pulse. Everything here runs on the UI thread.
use super::{support, LIMIT};
use std::{
    cell::{Cell, RefCell},
    collections::VecDeque,
    sync::{
        atomic::{AtomicUsize, Ordering},
        mpsc::{self, Receiver, Sender, SyncSender, TryRecvError},
        Arc,
    },
    time::Duration,
};
use support::diagnostic;

/// Most bytes the network thread queues for the UI thread before it waits for the UI thread to catch up.
pub(super) const INBOX_LIMIT: usize = 4 * LIMIT;

/// Envelopes from the preview host to the UI thread.
///
/// Unbounded in count and bounded in bytes. A count bound would deadlock synchronous host calls: the
/// UI thread blocks inside a plugin handler waiting for envelope 103, and the network thread, which
/// must read that 103, would be blocked sending the next queued envelope to the busy UI thread.
pub(super) struct Inbox {
    receiver: Receiver<(u32, Vec<u8>)>,
    queued: Arc<AtomicUsize>,
}
/// The network thread's end of an [`Inbox`].
pub(super) struct InboxSender {
    sender: Sender<(u32, Vec<u8>)>,
    queued: Arc<AtomicUsize>,
}
pub(super) fn inbox() -> (InboxSender, Inbox) {
    let (sender, receiver) = mpsc::channel();
    let queued = Arc::new(AtomicUsize::new(0));
    (
        InboxSender {
            sender,
            queued: Arc::clone(&queued),
        },
        Inbox { receiver, queued },
    )
}
impl InboxSender {
    /// Queues one envelope. `Err` means the UI side is gone. Waits only while more than
    /// [`INBOX_LIMIT`] bytes are already queued (a stalled UI thread), so a flood cannot grow the
    /// process without bound.
    pub(super) fn send(&self, kind: u32, bytes: Vec<u8>) -> Result<(), ()> {
        let length = bytes.len();
        while self.queued.load(Ordering::Acquire) + length > INBOX_LIMIT
            && self.queued.load(Ordering::Acquire) != 0
        {
            std::thread::sleep(Duration::from_millis(2));
        }
        self.queued.fetch_add(length, Ordering::AcqRel);
        self.sender.send((kind, bytes)).map_err(|_| {
            self.queued.fetch_sub(length, Ordering::AcqRel);
        })
    }
}
impl Inbox {
    pub(super) fn try_recv(&self) -> Result<(u32, Vec<u8>), TryRecvError> {
        let item = self.receiver.try_recv()?;
        self.queued.fetch_sub(item.1.len(), Ordering::AcqRel);
        Ok(item)
    }
}

pub(super) struct Session {
    pub(super) outgoing: SyncSender<Vec<u8>>,
    pub(super) incoming: Inbox,
    pub(super) pending: VecDeque<Vec<u8>>,
    pub(super) pending_bytes: usize,
    pub(super) frame_pending: bool,
}
thread_local! {
    pub(super) static SESSION: RefCell<Option<Session>> = const { RefCell::new(None) };
    pub(super) static ACCESSIBILITY: Cell<(i32,f32,i32)> = const { Cell::new((0,1.,0)) };
    pub(super) static THEME: Cell<i32> = const { Cell::new(1) };
}
pub(super) fn packet(kind: u32, body: &[u8]) -> Vec<u8> {
    let mut bytes = Vec::with_capacity(8 + body.len());
    bytes.extend(kind.to_le_bytes());
    bytes.extend((body.len() as u32).to_le_bytes());
    bytes.extend(body);
    bytes
}
pub(super) fn queue(kind: u32, body: &[u8]) {
    SESSION.with(|slot| {
        if let Some(session) = slot.borrow_mut().as_mut() {
            let bytes = packet(kind, body);
            // A stalled host must not grow the native process without a bound.
            if session.pending_bytes + bytes.len() > LIMIT {
                diagnostic("DotNative dev host is not consuming input; reconnect the preview.");
                return;
            }
            session.pending_bytes += bytes.len();
            session.pending.push_back(bytes);
        }
    });
}
pub(super) fn acknowledge_frame() {
    SESSION.with(|slot| {
        if let Some(session) = slot.borrow_mut().as_mut() {
            session.frame_pending = false;
        }
    });
}
pub(super) fn queue_frame() {
    SESSION.with(|slot| {
        if let Some(session) = slot.borrow_mut().as_mut() {
            if !session.frame_pending && session.pending_bytes <= LIMIT - 8 {
                session.frame_pending = true;
                session.pending.push_back(packet(9, &[]));
                session.pending_bytes += 8;
            }
        }
    });
}
