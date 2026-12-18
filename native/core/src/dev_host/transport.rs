//! Transport of the preview connection: endpoint and token configuration,
//! connecting with backoff and the network thread that frames the socket.
use super::handshake::{authenticate_renderer, HandshakeError, HANDSHAKE_TIMEOUT};
use super::session::InboxSender;
use super::{support, sync_host, trace_handshake, LIMIT};
use std::{
    io::{self, Read, Write},
    net::SocketAddr,
    sync::mpsc::Receiver,
};
#[cfg(not(all(target_os = "ios", not(target_abi = "sim"))))]
use std::{
    net::TcpStream,
    time::{Duration, Instant},
};
use support::diagnostic;

#[cfg(not(all(target_os = "ios", not(target_abi = "sim"))))]
pub(super) const CONNECT_TIMEOUT: Duration = Duration::from_secs(60);
pub(super) const PLATFORM: u32 = if cfg!(target_os = "ios") {
    1
} else if cfg!(target_os = "android") {
    2
} else if cfg!(target_os = "windows") {
    4
} else if cfg!(target_os = "linux") {
    5
} else {
    3
};
pub(super) const PORT: u16 = 4970 + PLATFORM as u16;
pub(super) fn preview_port(configured: Option<&str>) -> Result<u16, &'static str> {
    match configured {
        None => Ok(PORT),
        Some(value) => value
            .trim()
            .parse::<u16>()
            .ok()
            .filter(|port| *port != 0)
            .ok_or("DOTNATIVE_PREVIEW_PORT must be between 1 and 65535"),
    }
}
pub(super) fn preview_token(configured: Option<&str>) -> Result<Option<Vec<u8>>, &'static str> {
    configured
        .filter(|value| !value.is_empty())
        .map(support::parse_token)
        .transpose()
}

/// Delay before the next connection attempt: exponential from 25 ms, capped
/// at 1 s, so a ready host is reached quickly and a slow build is not hammered.
#[cfg(not(all(target_os = "ios", not(target_abi = "sim"))))]
pub(super) fn backoff(attempt: u32) -> Duration {
    Duration::from_millis((25u64 << attempt.min(6)).min(1000))
}

#[cfg(not(all(target_os = "ios", not(target_abi = "sim"))))]
pub(super) fn connect_with_backoff(
    address: SocketAddr,
    deadline: Duration,
) -> io::Result<TcpStream> {
    let started = Instant::now();
    let mut attempt = 0;
    loop {
        match TcpStream::connect_timeout(&address, Duration::from_millis(500)) {
            Ok(stream) => return Ok(stream),
            Err(error) => {
                trace_handshake(&format!("connect attempt {} failed: {error}", attempt + 1));
                let delay = backoff(attempt);
                if started.elapsed() + delay >= deadline {
                    return Err(io::Error::new(
                        io::ErrorKind::TimedOut,
                        format!(
                            "no DotNative preview host accepted connections on {address} within {} s (last error: {error}). Start the preview with `dotnative run`, or check that the managed host built and is running",
                            deadline.as_secs()
                        ),
                    ));
                }
                std::thread::sleep(delay);
                attempt += 1;
            }
        }
    }
}
pub(super) fn valid_envelope(kind: u32, length: usize) -> bool {
    (matches!(kind, 100 | 101) && (16..=LIMIT).contains(&length))
        || (kind == 102 && length == 0)
        || (kind == 103 && (13..=LIMIT).contains(&length))
}
/// Runs the connection of one session. When it ends for any reason, synchronous host calls waiting on
/// it are released so no native thread stays blocked.
pub(super) fn network(outgoing: Receiver<Vec<u8>>, incoming: InboxSender, generation: u64) {
    run(outgoing, incoming);
    sync_host::close(generation);
}
fn run(outgoing: Receiver<Vec<u8>>, incoming: InboxSender) {
    let configured = std::env::var(support::PORT_ENV).ok();
    let port = match preview_port(configured.as_deref()) {
        Ok(port) => port,
        Err(error) => {
            diagnostic(&format!("DotNative preview: {error}"));
            return;
        }
    };
    let token = std::env::var(support::TOKEN_ENV).ok();
    let key = match preview_token(token.as_deref()) {
        Ok(key) => key,
        Err(error) => {
            diagnostic(&format!("DotNative preview: {error}"));
            return;
        }
    };
    #[cfg(all(target_os = "ios", not(target_abi = "sim")))]
    let mut stream = match std::net::TcpListener::bind(SocketAddr::from(([127, 0, 0, 1], port)))
        .and_then(|listener| listener.accept())
    {
        Ok((stream, _)) => stream,
        Err(error) => {
            diagnostic(&format!("DotNative USB listener failed: {error}"));
            return;
        }
    };
    #[cfg(not(all(target_os = "ios", not(target_abi = "sim"))))]
    let mut stream =
        match connect_with_backoff(SocketAddr::from(([127, 0, 0, 1], port)), CONNECT_TIMEOUT) {
            Ok(stream) => stream,
            Err(error) => {
                diagnostic(&format!("DotNative preview could not start: {error}"));
                return;
            }
        };
    match &key {
        Some(key) => {
            let mut nonce = [0u8; 32];
            let result = support::os_random(&mut nonce)
                .map_err(HandshakeError::from)
                .and_then(|()| {
                    stream.set_read_timeout(Some(HANDSHAKE_TIMEOUT))?;
                    authenticate_renderer(&mut stream, key, nonce)?;
                    stream.set_read_timeout(None)?;
                    Ok(())
                });
            if let Err(error) = result {
                diagnostic(&format!("DotNative preview handshake failed: {error}"));
                let _ = stream.shutdown(std::net::Shutdown::Both);
                return;
            }
            trace_handshake("host authenticated");
        }
        None => diagnostic(
            "DotNative preview: DOTNATIVE_PREVIEW_TOKEN is not set; using an unauthenticated loopback connection. Launch through `dotnative run` to authenticate the host.",
        ),
    }
    let result = (|| -> io::Result<()> {
        trace_handshake("connected");
        stream.set_nodelay(true)?;
        let mut writer = stream.try_clone()?;
        std::thread::spawn(move || {
            trace_handshake("writer started");
            while let Ok(bytes) = outgoing.recv() {
                if bytes.starts_with(&1u32.to_le_bytes()) {
                    trace_handshake("writer received hello");
                }
                if writer.write_all(&bytes).is_err() {
                    break;
                }
            }
            let _ = writer.shutdown(std::net::Shutdown::Both);
        });
        read_envelopes(&mut stream, &incoming, key.is_some())
    })();
    diagnostic(&format!("DotNative preview disconnected ({result:?}); keeping the last frame. Restart the native preview after a host restart."));
}

/// Reads host envelopes until the stream ends. Envelope 103 goes straight to the blocked synchronous
/// caller; everything else is queued for the UI thread. Queuing never waits for the UI thread (see
/// `Inbox`), so a 103 behind queued input is always read, even while the UI thread is blocked inside a
/// plugin handler that waits for it.
pub(super) fn read_envelopes(
    stream: &mut impl Read,
    incoming: &InboxSender,
    authenticated: bool,
) -> io::Result<()> {
    loop {
        let mut header = [0u8; 8];
        stream.read_exact(&mut header)?;
        let kind = u32::from_le_bytes(header[..4].try_into().unwrap());
        let length = u32::from_le_bytes(header[4..].try_into().unwrap()) as usize;
        if !(valid_envelope(kind, length) || (authenticated && kind == 104 && length == 8)) {
            return Err(io::Error::new(
                io::ErrorKind::InvalidData,
                "invalid preview command envelope",
            ));
        }
        let mut bytes = vec![0; length];
        stream.read_exact(&mut bytes)?;
        if kind == 103 {
            // Synchronous host reply: straight to the blocked caller, never through the UI queue.
            sync_host::deliver(bytes);
            continue;
        }
        if incoming.send(kind, bytes).is_err() {
            return Ok(());
        }
        #[cfg(all(target_os = "windows", feature = "desktop"))]
        if kind != 102 {
            crate::platform::desktop::wake_ui();
        }
    }
}
