#!/usr/bin/env bash
# Rust core for iOS device + simulator and a NativeAOT/Xcode simulator app build.
source "$(dirname "$0")/_common.sh"
[[ "$(uname)" == Darwin ]] || { echo "ios job requires macOS" >&2; exit 2; }
step "Rust core for iOS"
cargo build --locked --release --manifest-path native/core/Cargo.toml --target aarch64-apple-ios
cargo build --locked --release --manifest-path native/core/Cargo.toml --target aarch64-apple-ios-sim
step "Lint Rust core for iOS"
cargo clippy --locked --manifest-path native/core/Cargo.toml --target aarch64-apple-ios-sim -- -D warnings
step "Counter for the iOS Simulator"
DOTNATIVE_MOBILE_OUTPUT="$ci_temp/ios-build" bash scripts/ci/build-mobile-app.sh ios Samples/Counter
