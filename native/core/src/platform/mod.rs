// Toolkit geometry and handle conversions (CGFloat, f32, i32, JNI jint); each value is produced by the adapter and validated before it reaches here, and invariants are documented where they are established.
#![allow(
    clippy::cast_possible_truncation,
    clippy::cast_possible_wrap,
    clippy::cast_sign_loss,
    clippy::unwrap_used
)]
#[cfg(target_os = "ios")]
pub mod ios;

#[cfg(target_os = "android")]
pub mod android;
#[cfg(target_os = "macos")]
pub mod macos;

#[cfg(all(feature = "desktop", any(target_os = "linux", target_os = "windows")))]
pub mod desktop;

#[cfg(any(
    test,
    target_os = "ios",
    target_os = "macos",
    all(feature = "desktop", target_os = "linux")
))]
pub(crate) mod text_echo;

#[cfg(any(target_os = "ios", target_os = "macos"))]
pub(crate) mod apple;

#[cfg(any(
    test,
    all(
        target_os = "windows",
        feature = "desktop",
        any(feature = "dev-host", feature = "managed-host")
    )
))]
mod frame_pump;

#[cfg(any(
    test,
    target_os = "macos",
    all(feature = "desktop", target_os = "linux")
))]
mod cell_pool;

#[cfg(all(feature = "dev-host", any(target_os = "macos", target_os = "linux")))]
mod virtual_list_smoke;

#[cfg(any(
    test,
    target_os = "ios",
    target_os = "android",
    target_os = "macos",
    all(feature = "desktop", target_os = "linux")
))]
pub(crate) mod row_recycling;

#[cfg(any(
    test,
    all(
        any(target_os = "windows", target_os = "linux"),
        feature = "desktop",
        any(feature = "dev-host", feature = "managed-host")
    )
))]
mod window_activity;
