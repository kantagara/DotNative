use super::handshake::*;
use super::session::*;
use super::transport::*;
use super::*;
use std::{
    collections::VecDeque,
    io::{self, Write},
    sync::mpsc,
    time::Duration,
};
#[test]
fn isolated_preview_port_rejects_invalid_endpoints() {
    assert_eq!(preview_port(None), Ok(PORT));
    assert_eq!(preview_port(Some("14974")), Ok(14974));
    for value in ["0", "65536", "-1", "", "localhost:4974"] {
        assert!(preview_port(Some(value)).is_err());
    }
}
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
    let expected = support::hmac_sha256(key, &[RENDERER_LABEL, &v, &host_nonce, &renderer_nonce]);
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
    let (renderer, host) = handshake(b"0123456789abcdef", b"fedcba9876543210", PROTOCOL_VERSION);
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
    let (_writer, incoming) = inbox();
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
    assert!(valid_envelope(103, 13) && valid_envelope(103, LIMIT));
    assert!(!valid_envelope(103, 12) && !valid_envelope(103, LIMIT + 1));
}

/// A synchronous host call blocks the UI thread inside a plugin handler while the host keeps sending
/// plugin envelopes (concurrent calls from several C# threads). The envelope 103 that unblocks it sits
/// behind them in the stream: the network thread must read past input the UI thread cannot take.
#[test]
fn a_sync_host_reply_is_read_while_the_ui_thread_is_blocked_with_queued_input() {
    let _serial = crate::plugins::TEST_SERIAL
        .lock()
        .unwrap_or_else(std::sync::PoisonError::into_inner);
    let (outgoing, wire) = mpsc::sync_channel(8);
    sync_host::open(outgoing);
    sync_host::mark_ready();
    let mut request = 77u64.to_le_bytes().to_vec();
    request.extend_from_slice(&5u32.to_le_bytes());
    request.extend_from_slice(&1u32.to_le_bytes());
    request.push(1);
    let caller = std::thread::spawn(move || sync_host::invoke(&request));
    wire.recv_timeout(Duration::from_secs(5)).unwrap(); // envelope 11 reached the host
    let mut stream = Vec::new();
    for _ in 0..200 {
        // More envelopes than the old 8-slot queue could hold: plugin traffic for a busy UI thread.
        stream.extend(packet(101, &[0u8; 16]));
    }
    let mut answer = 77u64.to_le_bytes().to_vec();
    answer.extend_from_slice(&0u32.to_le_bytes());
    answer.push(42);
    stream.extend(packet(103, &answer));
    let (sender, receiver) = inbox();
    let reader = std::thread::spawn(move || {
        // Nobody consumes `receiver` meanwhile: it plays the blocked UI thread.
        let result = read_envelopes(&mut io::Cursor::new(stream), &sender, false);
        (result, sender)
    });
    let reply = caller.join().unwrap();
    assert_eq!(reply, Ok(answer));
    let (result, _sender) = reader.join().unwrap();
    assert_eq!(result.unwrap_err().kind(), io::ErrorKind::UnexpectedEof);
    for _ in 0..200 {
        assert_eq!(receiver.try_recv().unwrap().0, 101);
    }
    assert!(receiver.try_recv().is_err());
    sync_host::close_current();
}

#[test]
fn geometry_requests_require_authentication_and_an_exact_nonce() {
    for (authenticated, len, accepted) in [(false, 8, false), (true, 7, false), (true, 8, true)] {
        let (sender, receiver) = inbox();
        let mut input = io::Cursor::new(packet(104, &[7; 8][..len]));
        let error = read_envelopes(&mut input, &sender, authenticated).unwrap_err();
        if accepted {
            assert_eq!(error.kind(), io::ErrorKind::UnexpectedEof);
            assert_eq!(receiver.try_recv().unwrap(), (104, vec![7; 8]));
        } else {
            assert_eq!(error.kind(), io::ErrorKind::InvalidData);
            assert!(receiver.try_recv().is_err());
        }
    }
}
