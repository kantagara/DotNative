//! Native control wire, validation and fallback tests, split by topic.
use super::*;
use crate::testing::BatchBuilder;
use crate::Kind;

mod dates;
mod support;
mod web;
mod wire;

use support::{mounted, DAY, JAN_2024};
