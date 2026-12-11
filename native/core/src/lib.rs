//! DotNative: binary commands, Flexbox layout and native platform presentation.
// Rust 1.94's Android TLS macro emits an internal initializer that triggers this
// lint even though our thread_local declarations already use const initializers.
#![cfg_attr(target_os = "android", allow(clippy::missing_const_for_thread_local))]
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
mod gradients;
mod image_fit;
mod locale;
#[cfg(feature = "managed-host")]
mod managed_host;
pub mod native_controls;
mod platform_view;
mod plugins;
mod session;
pub use error::{Error, Result};
pub use events::dotnative_poll_click;
pub use ffi::{
    dotnative_flush, dotnative_last_error, flush_commands, FLUSH_FATAL, FLUSH_OK, FLUSH_REJECTED,
};
pub mod platform;
mod protocol;
pub use engine::{Engine, Frame, Measure, Node, RequireNativeMeasure};
pub use protocol::{Kind, LayoutStyle, Style};
pub use session::initialize;
#[cfg(test)]
pub(crate) use session::ForeignThread;
// ENGINE is unused on targets whose adapter flushes through session::flush_with.
#[allow(unused_imports)]
pub(crate) use session::{bind_thread, mark_committed, ENGINE};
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
