//! Engine, wire and FFI unit tests, split by topic. Shared fixtures live in `support`.
// Test code: unwrap on known-good fixtures and small literal casts.
#![allow(
    clippy::cast_possible_truncation,
    clippy::cast_possible_wrap,
    clippy::cast_sign_loss,
    clippy::unwrap_used
)]
use super::*;
use crate::protocol::parse;
use crate::testing::BatchBuilder;

mod basics;
mod controls;
mod direction;
mod ffi;
mod fonts;
mod header;
mod images;
mod layout;
mod layout_css;
mod layout_extended;
mod navigation;
// Opcodes 55-56, node kind 17 and events 35-39 (modal presentation and back
// interception).
mod navigation_modal;
mod style;
pub(crate) mod support;
mod text;
mod wire;

pub(crate) use support::{engine, initial};
use support::{layout_payload, typography_payload, FixtureMeasure};
