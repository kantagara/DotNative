//! The C exports of the dev host (`dotnative_app_*`) and the per-tick pump that
//! moves commands, plugin replies and native events between the UI thread and
//! the network thread.
use super::session::{
    acknowledge_frame, inbox, queue, queue_frame, Session, ACCESSIBILITY, SESSION, THEME,
};
use super::transport::{network, PLATFORM};
use super::{sync_host, trace_handshake, LIMIT};
use std::{
    collections::VecDeque,
    sync::mpsc::{self, TrySendError},
};

/// Forward an application-defined menu command on the preview UI thread.
#[no_mangle]
pub extern "C" fn dotnative_preview_menu(command: u32) {
    queue(16, &command.to_le_bytes());
}

#[no_mangle]
pub extern "C" fn dotnative_app_start(width: f32, height: f32) -> i32 {
    if !width.is_finite() || !height.is_finite() || width <= 0. || height <= 0. {
        return -1;
    }
    let (tx, rx) = mpsc::sync_channel(64);
    let generation = sync_host::open(tx.clone());
    let (commands_tx, commands_rx) = inbox();
    SESSION.with(|slot| {
        *slot.borrow_mut() = Some(Session {
            outgoing: tx,
            incoming: commands_rx,
            pending: VecDeque::new(),
            pending_bytes: 0,
            frame_pending: false,
        })
    });
    std::thread::spawn(move || network(rx, commands_tx, generation));
    let mut hello = 1u32.to_le_bytes().to_vec();
    hello.extend(PLATFORM.to_le_bytes());
    hello.extend(width.to_le_bytes());
    hello.extend(height.to_le_bytes());
    THEME.with(|theme| hello.extend(theme.get().to_le_bytes()));
    ACCESSIBILITY.with(|p| {
        let (motion, scale, contrast) = p.get();
        hello.extend(motion.to_le_bytes());
        hello.extend(scale.to_le_bytes());
        hello.extend(contrast.to_le_bytes());
    });
    queue(1, &hello);
    trace_handshake("hello queued on UI thread");
    0
}
#[no_mangle]
pub extern "C" fn dotnative_app_insets(top: f32, bottom: f32, keyboard: f32) -> i32 {
    if !top.is_finite()
        || !bottom.is_finite()
        || !keyboard.is_finite()
        || top < 0.
        || bottom < 0.
        || keyboard < 0.
    {
        return -1;
    }
    0
}
#[no_mangle]
pub extern "C" fn dotnative_app_resize(width: f32, height: f32) -> i32 {
    if !width.is_finite() || !height.is_finite() || width < 0. || height < 0. {
        return -1;
    }
    let mut body = width.to_le_bytes().to_vec();
    body.extend(height.to_le_bytes());
    queue(2, &body);
    0
}
#[no_mangle]
pub extern "C" fn dotnative_app_accessibility(motion: i32, scale: f32, contrast: i32) -> i32 {
    if !(0..=1).contains(&motion)
        || !(0..=1).contains(&contrast)
        || !scale.is_finite()
        || !(0.5..=5.).contains(&scale)
    {
        return -1;
    }
    let changed = ACCESSIBILITY.with(|p| {
        let changed = p.get() != (motion, scale, contrast);
        p.set((motion, scale, contrast));
        changed
    });
    if changed {
        let mut bytes = motion.to_le_bytes().to_vec();
        bytes.extend(scale.to_le_bytes());
        bytes.extend(contrast.to_le_bytes());
        queue(8, &bytes);
    }
    0
}
#[no_mangle]
pub extern "C" fn dotnative_app_system_theme(theme: i32) -> i32 {
    if theme != 1 && theme != 2 {
        return -1;
    }
    THEME.with(|value| value.set(theme));
    queue(4, &theme.to_le_bytes());
    0
}
#[no_mangle]
pub extern "C" fn dotnative_app_activity(activity: i32) -> i32 {
    if !matches!(activity, 0..=2 | 4 | 5) {
        return -1;
    }
    queue(5, &activity.to_le_bytes());
    0
}
#[no_mangle]
pub extern "C" fn dotnative_app_stop() -> i32 {
    crate::plugins::dotnative_plugins_reset();
    sync_host::close_current();
    SESSION.with(|slot| slot.borrow_mut().take());
    0
}
#[no_mangle]
pub extern "C" fn dotnative_app_tick() -> i32 {
    tick(true)
}
pub(crate) fn tick(emit_frame: bool) -> i32 {
    // Release the session borrow before executing UIKit: native callbacks can
    // enqueue lifecycle changes while applying a committed tree.
    for _ in 0..8 {
        let bytes = SESSION.with(|slot| {
            slot.borrow()
                .as_ref()
                .and_then(|session| match session.incoming.try_recv() {
                    Ok(packet) => Some(packet),
                    Err(mpsc::TryRecvError::Empty) => None,
                    Err(mpsc::TryRecvError::Disconnected) => Some((0, Vec::new())),
                })
        });
        let Some((kind, bytes)) = bytes else {
            break;
        };
        if kind == 0 {
            SESSION.with(|slot| slot.borrow_mut().take());
            crate::plugins::dotnative_plugins_reset();
            sync_host::close_current();
            break;
        }
        if kind == 102 {
            acknowledge_frame();
            continue;
        }
        if kind == 104 {
            // Ordered with presentation. Only return parent-local layout, never node contents.
            let mut reply = bytes;
            crate::session::ENGINE.with(|slot| {
                let Ok(engine) = slot.try_borrow() else {
                    return;
                };
                let Some(engine) = engine.as_ref() else {
                    return;
                };
                if engine.node_count() > 8192 {
                    return;
                }
                for (id, _) in engine.nodes() {
                    let Ok(frame) = engine.frame(id) else {
                        reply.truncate(8);
                        return;
                    };
                    reply.extend(id.to_le_bytes());
                    for v in [frame.x, frame.y, frame.width, frame.height] {
                        reply.extend(v.to_le_bytes());
                    }
                }
            });
            // Optional trailer, sampled in the same UI tick as the frames.
            #[cfg(target_os = "macos")]
            if let Some(id) = crate::platform::macos::picker::selection() {
                reply.extend(id.to_le_bytes());
            }
            #[cfg(all(feature = "desktop", any(target_os = "linux", target_os = "windows")))]
            if let Some(id) = crate::platform::desktop::selection() {
                reply.extend(id.to_le_bytes());
            }
            queue(14, &reply);
            continue;
        }
        if kind == 101 {
            if crate::plugins::send(&bytes) != 0 {
                return -1;
            }
            continue;
        }
        // SAFETY: `bytes` is a live, initialized batch buffer owned by this loop; it is not mutated
        //         until `flush_commands` returns, and this runs on the UI thread that owns the engine.
        unsafe {
            crate::flush_commands(bytes.as_ptr(), bytes.len());
        }
        // Sent only after parsing, layout and native presentation have succeeded.
        queue(6, &[]);
    }
    for _ in 0..32 {
        let room = SESSION.with(|slot| {
            slot.borrow()
                .as_ref()
                .is_some_and(|s| s.pending_bytes < LIMIT - 1024 * 1024 - 20)
        });
        if !room {
            break;
        }
        // SAFETY: Size probe: a null buffer with capacity 0 writes nothing.
        let required = unsafe { crate::plugins::dotnative_poll_plugin(std::ptr::null_mut(), 0) };
        if required == 0 {
            break;
        }
        let mut reply = vec![0u8; required];
        let size =
            // SAFETY: `reply` is a live vector of exactly `reply.len()` writable bytes.
            unsafe { crate::plugins::dotnative_poll_plugin(reply.as_mut_ptr(), reply.len()) };
        if size == 0 {
            break;
        }
        queue(7, &reply[..size]);
    }
    for _ in 0..32 {
        let room = SESSION.with(|slot| {
            slot.borrow()
                .as_ref()
                .is_some_and(|s| s.pending_bytes < LIMIT - 1024 * 1024 - 20)
        });
        if !room {
            break;
        }
        // SAFETY: Size probe: a null buffer with capacity 0 writes nothing.
        let required = unsafe { crate::plugins::dotnative_poll_host(std::ptr::null_mut(), 0) };
        if required == 0 {
            break;
        }
        let mut request = vec![0u8; required];
        let size =
            // SAFETY: `request` is a live vector of exactly `request.len()` writable bytes.
            unsafe { crate::plugins::dotnative_poll_host(request.as_mut_ptr(), request.len()) };
        if size == 0 {
            break;
        }
        queue(10, &request[..size]);
    }
    for _ in 0..32 {
        let room =
            SESSION.with(|slot| slot.borrow().as_ref().is_some_and(|s| s.pending.len() < 64));
        if !room {
            break;
        }
        let mut event = vec![0u8; 4096];
        let mut count =
            // SAFETY: `event` is a live vector of exactly `event.len()` writable bytes.
            unsafe { crate::events::dotnative_poll_event(event.as_mut_ptr(), event.len()) };
        if count == 0 {
            break;
        }
        if count > event.len() {
            if count > LIMIT {
                return -1;
            }
            event.resize(count, 0);
            // SAFETY: `event` was just resized to `event.len()` writable bytes.
            count = unsafe { crate::events::dotnative_poll_event(event.as_mut_ptr(), event.len()) };
        }
        queue(3, &event[..count]);
    }
    if emit_frame {
        queue_frame();
    }
    SESSION.with(|slot| {
        if let Some(session) = slot.borrow_mut().as_mut() {
            while let Some(bytes) = session.pending.pop_front() {
                let length = bytes.len();
                let hello = bytes.starts_with(&1u32.to_le_bytes());
                if hello {
                    trace_handshake("UI tick sending hello");
                }
                match session.outgoing.try_send(bytes) {
                    Ok(()) => {
                        session.pending_bytes -= length;
                        if hello {
                            sync_host::mark_ready();
                        }
                    }
                    Err(TrySendError::Full(bytes)) => {
                        session.pending.push_front(bytes);
                        break;
                    }
                    Err(TrySendError::Disconnected(_)) => {
                        session.pending.clear();
                        session.pending_bytes = 0;
                        break;
                    }
                }
            }
        }
    });
    0
}
