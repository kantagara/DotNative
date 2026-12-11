//! The one preview session of this process: its queues and the pending frame
//! pulse. Everything here runs on the UI thread.
use super::{support, LIMIT};
use std::{
    cell::{Cell, RefCell},
    collections::VecDeque,
    sync::mpsc::{Receiver, SyncSender},
};
use support::diagnostic;

pub(super) struct Session {
    pub(super) outgoing: SyncSender<Vec<u8>>,
    pub(super) incoming: Receiver<(u32, Vec<u8>)>,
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
