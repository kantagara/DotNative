//! DotNative: binary commands, Flexbox layout and native platform presentation.
// Rust 1.94's Android TLS macro emits an internal initializer that triggers this
// lint even though our thread_local declarations already use const initializers.
#![cfg_attr(target_os = "android", allow(clippy::missing_const_for_thread_local))]
// A build without any platform adapter (the plain host build on Linux or Windows,
// used for the engine tests) has no caller for the presentation-side helpers.
#![cfg_attr(
    not(any(
        target_os = "ios",
        target_os = "macos",
        target_os = "android",
        feature = "desktop"
    )),
    allow(dead_code, unused_imports)
)]
#[cfg(all(feature = "dev-host", feature = "managed-host"))]
compile_error!("Use either dev-host or managed-host, not both.");
mod accessibility;
pub mod app_assets;
#[cfg(any(test, not(target_os = "android")))]
mod box_geometry;
#[cfg(feature = "dev-host")]
mod dev_host;
pub mod diagnostics;
mod engine;
mod error;
mod events;
mod ffi;
mod gestures;
#[cfg(test)]
mod gradients;
mod ids;
#[cfg(any(
    test,
    target_os = "macos",
    all(feature = "desktop", target_os = "linux")
))]
mod image_fit;
#[cfg(any(target_os = "ios", test))]
mod list_anchor;
mod locale;
#[cfg(feature = "managed-host")]
mod managed_host;
pub mod memory;
pub mod native_controls;
mod platform_view;
mod plugins;
mod session;
mod session_state;
pub use error::{Error, Result};
pub use events::dotnative_poll_click;
pub use ffi::{
    dotnative_flush, dotnative_last_error, flush_commands, FLUSH_FATAL, FLUSH_OK, FLUSH_REJECTED,
};
pub mod platform;
mod protocol;
pub use engine::{Engine, Frame, Measure, Node, PresentDelta, RequireNativeMeasure};
pub use protocol::{Kind, LayoutStyle, Style};
pub use session::initialize;
#[cfg(test)]
pub(crate) use session::ForeignThread;
pub(crate) use session::{bind_thread, mark_committed};
pub use taffy::{AvailableSpace, Size};

// Batch writer for tests and for the desktop/macOS dev-host smokes.
#[cfg(any(
    test,
    all(
        feature = "dev-host",
        any(
            target_os = "macos",
            all(feature = "desktop", any(target_os = "linux", target_os = "windows"))
        )
    )
))]
mod testing;
#[cfg(test)]
mod tests;

mod font_assets;
