//! Development-only loopback transport. Networking stays off the OS UI thread;
//! the UI thread alone consumes commands, computes layout and polls native input.
//!
//! When the launcher supplies a per-launch secret (`DOTNATIVE_PREVIEW_TOKEN`),
//! both peers prove knowledge of it before any UI or plugin traffic flows:
//!
//! ```text
//! renderer -> host  kind 10  "DNPV" | protocol u32 | renderer nonce[32]
//! host -> renderer  kind 11  protocol u32 | host nonce[32] | HMAC(K, HOST_LABEL | v | Nr | Nh)
//! renderer -> host  kind 12  HMAC(K, RENDERER_LABEL | v | Nh | Nr)
//! host -> renderer  kind 13  reason u32 | host protocol u32   (rejection, then close)
//! ```
//!
//! Only then does the renderer's ordinary hello (kind 1) follow. A renderer
//! without a token keeps the legacy unauthenticated exchange (mobile previews
//! whose launch path cannot carry a secret yet) and says so in diagnostics.
use std::{
    cell::{Cell, RefCell},
    collections::VecDeque,
    io::{self, Read, Write},
    net::SocketAddr,
    sync::mpsc::{self, Receiver, SyncSender, TrySendError},
    time::Duration,
};
#[cfg(not(all(target_os = "ios", not(target_abi = "sim"))))]
use std::{net::TcpStream, time::Instant};

#[path = "dev_host_support.rs"]
mod support;
use support::diagnostic;

fn trace_handshake(message: &str) {
    if std::env::var_os("DOTNATIVE_DEVHOST_TRACE").is_some() {
        diagnostic(&format!("DotNative handshake: {message}"));
    }
}
const LIMIT: usize = 16 * 1024 * 1024;
const PROTOCOL_VERSION: u32 = crate::protocol::PROTOCOL_VERSION as u32;
const AUTH_MAGIC: &[u8; 4] = b"DNPV";
const HOST_LABEL: &[u8] = b"DotNative preview host\0";
const RENDERER_LABEL: &[u8] = b"DotNative preview renderer\0";
const KIND_AUTH_HELLO: u32 = 10;
const KIND_AUTH_CHALLENGE: u32 = 11;
const KIND_AUTH_RESPONSE: u32 = 12;
const KIND_AUTH_REJECT: u32 = 13;
const HANDSHAKE_TIMEOUT: Duration = Duration::from_secs(10);
#[cfg(not(all(target_os = "ios", not(target_abi = "sim"))))]
const CONNECT_TIMEOUT: Duration = Duration::from_secs(60);
const PLATFORM: u32 = if cfg!(target_os = "ios") {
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
const PORT: u16 = 4970 + PLATFORM as u16;
fn preview_port(configured: Option<&str>) -> Result<u16, &'static str> {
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
fn preview_token(configured: Option<&str>) -> Result<Option<Vec<u8>>, &'static str> {
    configured
        .filter(|value| !value.is_empty())
        .map(support::parse_token)
        .transpose()
}

#[derive(Debug, PartialEq)]
enum HandshakeError {
    Io(io::ErrorKind, String),
    /// The peer answered with something other than the expected frame.
    Protocol(&'static str),
    VersionMismatch {
        renderer: u32,
        host: u32,
    },
    /// The host's proof did not match: it does not hold this launch's token.
    HostNotAuthenticated,
    /// The host refused the renderer (reason code from the rejection frame).
    Rejected(u32),
}
impl From<io::Error> for HandshakeError {
    fn from(error: io::Error) -> Self {
        HandshakeError::Io(error.kind(), error.to_string())
    }
}
impl std::fmt::Display for HandshakeError {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            Self::Io(_, error) => write!(f, "connection failed during authentication: {error}"),
            Self::Protocol(what) => write!(f, "peer is not a DotNative preview host ({what})"),
            Self::VersionMismatch { renderer, host } => write!(
                f,
                "protocol version mismatch: renderer {renderer}, host {host}; rebuild both from the same SDK"
            ),
            Self::HostNotAuthenticated => f.write_str(
                "the process listening on the preview port does not hold this launch's token; refusing to render its UI",
            ),
            Self::Rejected(2) => {
                f.write_str("host rejected the renderer: authentication failed (token mismatch)")
            }
            Self::Rejected(3) => f.write_str(
                "host rejected the renderer: host was started without DOTNATIVE_PREVIEW_TOKEN",
            ),
            Self::Rejected(reason) => write!(f, "host rejected the renderer (reason {reason})"),
        }
    }
}

fn read_frame(stream: &mut impl Read, max: usize) -> Result<(u32, Vec<u8>), HandshakeError> {
    let mut header = [0u8; 8];
    stream.read_exact(&mut header)?;
    let kind = u32::from_le_bytes(header[..4].try_into().unwrap());
    let length = u32::from_le_bytes(header[4..].try_into().unwrap()) as usize;
    if length > max {
        return Err(HandshakeError::Protocol("oversized handshake frame"));
    }
    let mut body = vec![0; length];
    stream.read_exact(&mut body)?;
    Ok((kind, body))
}

/// Renderer side of the mutual challenge-response. Never transmits the key.
fn authenticate_renderer(
    stream: &mut (impl Read + Write),
    key: &[u8],
    renderer_nonce: [u8; 32],
) -> Result<(), HandshakeError> {
    let version = PROTOCOL_VERSION.to_le_bytes();
    let mut hello = AUTH_MAGIC.to_vec();
    hello.extend(version);
    hello.extend(renderer_nonce);
    stream.write_all(&packet(KIND_AUTH_HELLO, &hello))?;
    let (kind, body) = read_frame(stream, 68)?;
    if kind == KIND_AUTH_REJECT && body.len() == 8 {
        let reason = u32::from_le_bytes(body[..4].try_into().unwrap());
        let host = u32::from_le_bytes(body[4..].try_into().unwrap());
        if reason == 1 {
            return Err(HandshakeError::VersionMismatch {
                renderer: PROTOCOL_VERSION,
                host,
            });
        }
        return Err(HandshakeError::Rejected(reason));
    }
    if kind != KIND_AUTH_CHALLENGE || body.len() != 68 {
        return Err(HandshakeError::Protocol("unexpected challenge frame"));
    }
    let host_version = u32::from_le_bytes(body[..4].try_into().unwrap());
    let host_nonce = &body[4..36];
    let expected =
        support::hmac_sha256(key, &[HOST_LABEL, &body[..4], &renderer_nonce, host_nonce]);
    // Verify the proof before trusting any other field the host claims.
    if !support::constant_time_eq(&expected, &body[36..]) {
        return Err(HandshakeError::HostNotAuthenticated);
    }
    if host_version != PROTOCOL_VERSION {
        return Err(HandshakeError::VersionMismatch {
            renderer: PROTOCOL_VERSION,
            host: host_version,
        });
    }
    let proof = support::hmac_sha256(
        key,
        &[RENDERER_LABEL, &version, host_nonce, &renderer_nonce],
    );
    stream.write_all(&packet(KIND_AUTH_RESPONSE, &proof))?;
    Ok(())
}

/// Delay before the next connection attempt: exponential from 25 ms, capped
/// at 1 s, so a ready host is reached quickly and a slow build is not hammered.
fn backoff(attempt: u32) -> Duration {
    Duration::from_millis((25u64 << attempt.min(6)).min(1000))
}

#[cfg(not(all(target_os = "ios", not(target_abi = "sim"))))]
fn connect_with_backoff(address: SocketAddr, deadline: Duration) -> io::Result<TcpStream> {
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
struct Session {
    outgoing: SyncSender<Vec<u8>>,
    incoming: Receiver<(u32, Vec<u8>)>,
    pending: VecDeque<Vec<u8>>,
    pending_bytes: usize,
    frame_pending: bool,
}
thread_local! {
    static SESSION: RefCell<Option<Session>> = const { RefCell::new(None) };
    static ACCESSIBILITY: Cell<(i32,f32,i32)> = const { Cell::new((0,1.,0)) };
    static THEME: Cell<i32> = const { Cell::new(1) };
}
fn packet(kind: u32, body: &[u8]) -> Vec<u8> {
    let mut bytes = Vec::with_capacity(8 + body.len());
    bytes.extend(kind.to_le_bytes());
    bytes.extend((body.len() as u32).to_le_bytes());
    bytes.extend(body);
    bytes
}
fn queue(kind: u32, body: &[u8]) {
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
fn valid_envelope(kind: u32, length: usize) -> bool {
    (matches!(kind, 100 | 101) && (16..=LIMIT).contains(&length)) || (kind == 102 && length == 0)
}
fn acknowledge_frame() {
    SESSION.with(|slot| {
        if let Some(session) = slot.borrow_mut().as_mut() {
            session.frame_pending = false;
        }
    });
}
fn queue_frame() {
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
fn network(outgoing: Receiver<Vec<u8>>, incoming: SyncSender<(u32, Vec<u8>)>) {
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
        loop {
            let mut header = [0u8; 8];
            stream.read_exact(&mut header)?;
            let kind = u32::from_le_bytes(header[..4].try_into().unwrap());
            let length = u32::from_le_bytes(header[4..].try_into().unwrap()) as usize;
            if !valid_envelope(kind, length) {
                return Err(io::Error::new(
                    io::ErrorKind::InvalidData,
                    "invalid preview command envelope",
                ));
            }
            let mut bytes = vec![0; length];
            stream.read_exact(&mut bytes)?;
            if incoming.send((kind, bytes)).is_err() {
                return Ok(());
            }
            #[cfg(all(target_os = "windows", feature = "desktop"))]
            if kind != 102 {
                crate::platform::desktop::wake_ui();
            }
        }
    })();
    diagnostic(&format!("DotNative preview disconnected ({result:?}); keeping the last frame. Restart the native preview after a host restart."));
}
#[no_mangle]
pub extern "C" fn dotnative_app_start(width: f32, height: f32) -> i32 {
    if !width.is_finite() || !height.is_finite() || width <= 0. || height <= 0. {
        return -1;
    }
    let (tx, rx) = mpsc::sync_channel(64);
    let (commands_tx, commands_rx) = mpsc::sync_channel(8);
    SESSION.with(|slot| {
        *slot.borrow_mut() = Some(Session {
            outgoing: tx,
            incoming: commands_rx,
            pending: VecDeque::new(),
            pending_bytes: 0,
            frame_pending: false,
        })
    });
    std::thread::spawn(move || network(rx, commands_tx));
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
    if !(0..=2).contains(&activity) {
        return -1;
    }
    queue(5, &activity.to_le_bytes());
    0
}
#[no_mangle]
pub extern "C" fn dotnative_app_stop() -> i32 {
    crate::plugins::dotnative_plugins_reset();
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
            break;
        }
        if kind == 102 {
            acknowledge_frame();
            continue;
        }
        if kind == 101 {
            if crate::plugins::send(&bytes) != 0 {
                return -1;
            }
            continue;
        }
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
        let required = unsafe { crate::plugins::dotnative_poll_plugin(std::ptr::null_mut(), 0) };
        if required == 0 {
            break;
        }
        let mut reply = vec![0u8; required];
        let size =
            unsafe { crate::plugins::dotnative_poll_plugin(reply.as_mut_ptr(), reply.len()) };
        if size == 0 {
            break;
        }
        queue(7, &reply[..size]);
    }
    for _ in 0..32 {
        let room =
            SESSION.with(|slot| slot.borrow().as_ref().is_some_and(|s| s.pending.len() < 64));
        if !room {
            break;
        }
        let mut event = vec![0u8; 4096];
        let mut count =
            unsafe { crate::events::dotnative_poll_event(event.as_mut_ptr(), event.len()) };
        if count == 0 {
            break;
        }
        if count > event.len() {
            if count > LIMIT {
                return -1;
            }
            event.resize(count, 0);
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
                if bytes.starts_with(&1u32.to_le_bytes()) {
                    trace_handshake("UI tick sending hello");
                }
                match session.outgoing.try_send(bytes) {
                    Ok(()) => session.pending_bytes -= length,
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

#[cfg(test)]
mod tests {
    #[test]
    fn isolated_preview_port_rejects_invalid_endpoints() {
        assert_eq!(super::preview_port(None), Ok(super::PORT));
        assert_eq!(super::preview_port(Some("14974")), Ok(14974));
        for value in ["0", "65536", "-1", "", "localhost:4974"] {
            assert!(super::preview_port(Some(value)).is_err());
        }
    }
    use super::*;
    use std::net::{TcpListener, TcpStream};

    /// Reference host side of the handshake (mirrors tools/DotNative.DevHost).
    fn serve(stream: &mut TcpStream, key: &[u8], version: u32) -> Result<(), &'static str> {
        let (kind, body) = read_frame(stream, 40).map_err(|_| "read hello")?;
        if kind != KIND_AUTH_HELLO || body.len() != 40 || &body[..4] != AUTH_MAGIC {
            return Err("bad hello");
        }
        let renderer_nonce = body[8..].to_vec();
        if u32::from_le_bytes(body[4..8].try_into().unwrap()) != version {
            let mut reject = 1u32.to_le_bytes().to_vec();
            reject.extend(version.to_le_bytes());
            stream
                .write_all(&packet(KIND_AUTH_REJECT, &reject))
                .unwrap();
            return Err("version");
        }
        let host_nonce = [7u8; 32];
        let v = version.to_le_bytes();
        let mut challenge = v.to_vec();
        challenge.extend(host_nonce);
        challenge.extend(support::hmac_sha256(
            key,
            &[HOST_LABEL, &v, &renderer_nonce, &host_nonce],
        ));
        stream
            .write_all(&packet(KIND_AUTH_CHALLENGE, &challenge))
            .unwrap();
        let (kind, proof) = read_frame(stream, 32).map_err(|_| "read response")?;
        let expected =
            support::hmac_sha256(key, &[RENDERER_LABEL, &v, &host_nonce, &renderer_nonce]);
        if kind != KIND_AUTH_RESPONSE || !support::constant_time_eq(&proof, &expected) {
            return Err("renderer proof");
        }
        Ok(())
    }

    fn handshake(
        renderer_key: &'static [u8],
        host_key: &'static [u8],
        version: u32,
    ) -> (Result<(), HandshakeError>, Result<(), &'static str>) {
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        let address = listener.local_addr().unwrap();
        let host = std::thread::spawn(move || {
            let (mut stream, _) = listener.accept().unwrap();
            serve(&mut stream, host_key, version)
        });
        let mut stream = connect_with_backoff(address, Duration::from_secs(5)).unwrap();
        stream
            .set_read_timeout(Some(Duration::from_secs(5)))
            .unwrap();
        let renderer = authenticate_renderer(&mut stream, renderer_key, [3u8; 32]);
        drop(stream);
        (renderer, host.join().unwrap())
    }

    #[test]
    fn handshake_authenticates_both_directions() {
        assert_eq!(
            handshake(b"0123456789abcdef", b"0123456789abcdef", PROTOCOL_VERSION),
            (Ok(()), Ok(()))
        );
        // A squatting listener without the token cannot prove itself, and the
        // renderer never answers it with a usable proof.
        let (renderer, host) =
            handshake(b"0123456789abcdef", b"fedcba9876543210", PROTOCOL_VERSION);
        assert_eq!(renderer, Err(HandshakeError::HostNotAuthenticated));
        assert!(host.is_err());
        let (renderer, _) = handshake(b"0123456789abcdef", b"0123456789abcdef", 99);
        assert_eq!(
            renderer,
            Err(HandshakeError::VersionMismatch {
                renderer: PROTOCOL_VERSION,
                host: 99
            })
        );
    }

    #[test]
    fn connection_backoff_is_exponential_bounded_and_times_out() {
        let delays: Vec<u64> = (0..9).map(|n| backoff(n).as_millis() as u64).collect();
        assert_eq!(delays, [25, 50, 100, 200, 400, 800, 1000, 1000, 1000]);
        // Bind then drop to obtain a loopback port that refuses connections.
        let address = TcpListener::bind("127.0.0.1:0")
            .unwrap()
            .local_addr()
            .unwrap();
        let started = std::time::Instant::now();
        let error = connect_with_backoff(address, Duration::from_millis(300)).unwrap_err();
        assert_eq!(error.kind(), io::ErrorKind::TimedOut);
        assert!(error.to_string().contains("no DotNative preview host"));
        assert!(started.elapsed() < Duration::from_secs(3));
    }

    #[test]
    fn token_configuration_is_optional_but_validated() {
        assert_eq!(preview_token(None), Ok(None));
        assert_eq!(preview_token(Some("")), Ok(None));
        assert_eq!(
            preview_token(Some(&"ab".repeat(16))),
            Ok(Some(vec![0xab; 16]))
        );
        assert!(preview_token(Some("short")).is_err());
    }

    #[test]
    fn frame_pulses_are_bounded_until_acknowledged() {
        let (outgoing, _reader) = mpsc::sync_channel(1);
        let (_writer, incoming) = mpsc::sync_channel(1);
        SESSION.with(|slot| {
            *slot.borrow_mut() = Some(Session {
                outgoing,
                incoming,
                pending: VecDeque::new(),
                pending_bytes: 0,
                frame_pending: false,
            })
        });
        for _ in 0..100 {
            queue_frame();
        }
        SESSION.with(|slot| {
            let mut slot = slot.borrow_mut();
            let session = slot.as_mut().unwrap();
            assert_eq!(session.pending.len(), 1);
            assert_eq!(session.pending_bytes, 8);
            assert_eq!(session.pending.pop_front().unwrap(), packet(9, &[]));
            session.pending_bytes = 0;
        });
        acknowledge_frame();
        queue_frame();
        SESSION.with(|slot| assert_eq!(slot.borrow_mut().take().unwrap().pending.len(), 1));
        assert!(valid_envelope(102, 0));
        assert!(!valid_envelope(102, 16));
        assert!(!valid_envelope(100, 0));
        assert!(valid_envelope(100, 16));
    }
}
