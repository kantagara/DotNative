#!/usr/bin/env bash
# Advisories, licenses, bans and sources for both Rust crates.
source "$(dirname "$0")/_common.sh"
require cargo-deny "rustup toolchain install 1.95.0 --profile minimal && cargo +1.95.0 install --locked cargo-deny@0.22.3"
for manifest in native/core/Cargo.toml native/skia-layout/Cargo.toml; do
  step "cargo deny $manifest"; cargo deny --manifest-path "$manifest" check
done
