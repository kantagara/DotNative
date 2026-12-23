#!/bin/bash
# Builds the Rust core static library for a .NET runtime identifier. Called by
# eng/DotNative.Development.targets when samples develop against source.
set -euo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
case "$1" in
  ios-arm64) target=aarch64-apple-ios ;;
  iossimulator-arm64) target=aarch64-apple-ios-sim ;;
  osx-arm64) target=aarch64-apple-darwin ;;
  linux-bionic-arm64 | linux-bionic-arm | linux-bionic-x64)
    case "$1" in
      linux-bionic-arm64) target=aarch64-linux-android ;;
      linux-bionic-arm) target=armv7-linux-androideabi ;;
      linux-bionic-x64) target=x86_64-linux-android ;;
    esac
    # shellcheck source=eng/android-ndk.sh
    source "$repo/eng/android-ndk.sh"
    dotnative_android_ndk
    ;;
  *) echo "Unsupported DotNative development RID: $1" >&2; exit 1 ;;
esac
cargo build --locked --manifest-path "$repo/native/core/Cargo.toml" --release --target "$target"
