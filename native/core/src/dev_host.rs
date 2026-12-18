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
// Toolkit geometry and handle conversions (CGFloat, f32, i32, JNI jint); each value is produced by the adapter and validated before it reaches here, and invariants are documented where they are established.
#![allow(
    clippy::cast_possible_truncation,
    clippy::cast_possible_wrap,
    clippy::cast_sign_loss,
    clippy::unwrap_used
)]
#[path = "dev_host_support.rs"]
mod support;
use support::diagnostic;

mod exports;
mod handshake;
mod session;
mod sync_host;
#[cfg(test)]
mod tests;
mod transport;

// The desktop adapters drive the dev host directly; other targets reach it
// through the C exports.
#[cfg(all(feature = "desktop", any(target_os = "linux", target_os = "windows")))]
pub use exports::*;

// Synchronous native-to-managed calls (`dotnative_host_invoke` without an in-process host).
pub(crate) use sync_host::invoke as invoke_sync;

fn trace_handshake(message: &str) {
    if std::env::var_os("DOTNATIVE_DEVHOST_TRACE").is_some() {
        diagnostic(&format!("DotNative handshake: {message}"));
    }
}
const LIMIT: usize = 16 * 1024 * 1024;
const PROTOCOL_VERSION: u32 = crate::protocol::PROTOCOL_VERSION as u32;
