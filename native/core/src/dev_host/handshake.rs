//! Renderer side of the preview handshake: frame reading, the mutual
//! challenge-response and its error type.
use super::session::packet;
use super::{support, PROTOCOL_VERSION};
use std::{
    io::{self, Read, Write},
    time::Duration,
};

pub(super) const AUTH_MAGIC: &[u8; 4] = b"DNPV";
pub(super) const HOST_LABEL: &[u8] = b"DotNative preview host\0";
pub(super) const RENDERER_LABEL: &[u8] = b"DotNative preview renderer\0";
pub(super) const KIND_AUTH_HELLO: u32 = 10;
pub(super) const KIND_AUTH_CHALLENGE: u32 = 11;
pub(super) const KIND_AUTH_RESPONSE: u32 = 12;
pub(super) const KIND_AUTH_REJECT: u32 = 13;
pub(super) const HANDSHAKE_TIMEOUT: Duration = Duration::from_secs(10);
#[derive(Debug, PartialEq)]
pub(super) enum HandshakeError {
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

pub(super) fn read_frame(
    stream: &mut impl Read,
    max: usize,
) -> Result<(u32, Vec<u8>), HandshakeError> {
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
pub(super) fn authenticate_renderer(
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
