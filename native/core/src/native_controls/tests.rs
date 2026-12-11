//! Native control wire, validation and fallback tests, split by topic.
// Test code: unwrap on known-good fixtures and small literal casts.
#![allow(
    clippy::cast_possible_truncation,
    clippy::cast_possible_wrap,
    clippy::cast_sign_loss,
    clippy::unwrap_used
)]
use super::*;
use crate::testing::BatchBuilder;
use crate::Kind;

mod dates;
mod support;
mod web;
mod wire;

use support::{mounted, DAY, JAN_2024};
