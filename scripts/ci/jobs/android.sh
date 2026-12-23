#!/usr/bin/env bash
# Rust core for Android (arm64-v8a, armeabi-v7a, x86_64) and a NativeAOT/Gradle APK build.
# Needs an Android SDK/NDK (found by eng/android-ndk.sh) and JDK 17+.
source "$(dirname "$0")/_common.sh"
source eng/android-ndk.sh
dotnative_android_ndk
step "Rust core for Android"
cargo build --locked --release --manifest-path native/core/Cargo.toml --target aarch64-linux-android
rustup target add armv7-linux-androideabi
cargo build --locked --release --manifest-path native/core/Cargo.toml --target armv7-linux-androideabi
cargo build --locked --release --manifest-path native/core/Cargo.toml --target x86_64-linux-android
step "Lint Rust core for Android"
cargo clippy --locked --manifest-path native/core/Cargo.toml --target aarch64-linux-android -- -D warnings
step "Counter APK"; bash scripts/ci/build-mobile-app.sh android Samples/Counter
step "Counter APK for 32-bit phones"; bash scripts/ci/build-mobile-app.sh android Samples/Counter linux-bionic-arm
