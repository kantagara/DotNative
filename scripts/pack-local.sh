#!/bin/bash
# Builds the Rust core for every packaged target and packs all DotNative
# NuGet packages into a local feed (default: bin/packages).
#
#   bash scripts/pack-local.sh
#   DOTNATIVE_ANDROID_ABIS="arm64-v8a x86_64" bash scripts/pack-local.sh
#   DOTNATIVE_PACKAGE_FEED=/tmp/feed bash scripts/pack-local.sh
#
# Requires macOS (Apple packages) and an Android NDK (see eng/android-ndk.sh
# for how it is located). Works on Apple silicon and Intel hosts.
set -euo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
feed="${DOTNATIVE_PACKAGE_FEED:-$repo/bin/packages}"
android_abis="${DOTNATIVE_ANDROID_ABIS:-arm64-v8a}"
manifest="$repo/native/core/Cargo.toml"

if [ "$(uname -s)" != Darwin ]; then
  echo "pack-local.sh packs the iOS and macOS native packages and must run on macOS." >&2
  exit 1
fi
# shellcheck source=eng/android-ndk.sh
source "$repo/eng/android-ndk.sh"
dotnative_android_ndk
echo "Host: $(uname -s) $(uname -m); NDK: $ANDROID_NDK_HOME; Android ABIs: $android_abis"

targets=(aarch64-apple-ios aarch64-apple-ios-sim aarch64-apple-darwin)
for abi in $android_abis; do
  case "$abi" in
    arm64-v8a) targets+=(aarch64-linux-android) ;;
    # Emulator ABI. Built for local x86_64 emulators; the Android package
    # currently ships linux-bionic-arm64 only.
    x86_64) targets+=(x86_64-linux-android) ;;
    *) echo "Unsupported Android ABI: $abi (use arm64-v8a and/or x86_64)" >&2; exit 1 ;;
  esac
done
rustup target add "${targets[@]}" >/dev/null
for target in "${targets[@]}"; do
  cargo build --locked --manifest-path "$manifest" --release --target "$target"
done

bash "$repo/scripts/pack.sh" "$feed"
