#!/bin/bash
# Builds the Rust core for every packaged target and packs all DotNative
# NuGet packages into a local feed (default: bin/packages).
#
#   bash scripts/pack-local.sh
#   DOTNATIVE_ANDROID_ABIS="arm64-v8a armeabi-v7a x86_64" bash scripts/pack-local.sh
#   DOTNATIVE_PACKAGE_FEED=/tmp/feed bash scripts/pack-local.sh
#
# Between releases Directory.Build.props holds the last published version, so a
# plain local pack shares its number with nuget.org. Pass a version to stamp a
# temporary clone of HEAD and pack the pinned plugins against it:
#   DOTNATIVE_PACKAGE_VERSION=0.1.0-rc.5.local.1 \
#     DOTNATIVE_PACKAGE_FEED=/tmp/new-feed bash scripts/pack-local.sh
#
# Requires macOS (Apple packages) and an Android NDK (see eng/android-ndk.sh
# for how it is located). Works on Apple silicon and Intel hosts.
set -euo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
feed="${DOTNATIVE_PACKAGE_FEED:-$repo/bin/packages}"
android_abis="${DOTNATIVE_ANDROID_ABIS:-arm64-v8a armeabi-v7a}"
manifest="$repo/native/core/Cargo.toml"
version="${DOTNATIVE_PACKAGE_VERSION:-}"
if [ -n "$version" ]; then
  if [ -d "$feed" ] && [ -n "$(ls -A "$feed")" ]; then
    echo "Use a new or empty feed for candidate $version: $feed" >&2
    exit 1
  fi
  if ! git -C "$repo" diff --quiet HEAD; then
    echo "Commit the changes first. A candidate is packed from HEAD." >&2
    exit 1
  fi
  status=$(curl -sS -o /dev/null -w '%{http_code}' \
    "https://api.nuget.org/v3-flatcontainer/dotnative/$version/dotnative.nuspec")
  if [ "$status" != 404 ]; then
    echo "Expected DotNative $version to be unpublished, NuGet.org returned HTTP $status." >&2
    exit 1
  fi
fi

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
    armeabi-v7a) targets+=(armv7-linux-androideabi) ;;
    # Emulator ABI. Built for local x86_64 emulators; the Android package does not ship it.
    x86_64) targets+=(x86_64-linux-android) ;;
    *) echo "Unsupported Android ABI: $abi (use arm64-v8a, armeabi-v7a, x86_64)" >&2; exit 1 ;;
  esac
done
rustup target add "${targets[@]}" >/dev/null
for target in "${targets[@]}"; do
  cargo build --locked --manifest-path "$manifest" --release --target "$target"
done

if [ -z "$version" ]; then
  exec bash "$repo/scripts/pack.sh" "$feed"
fi
stamped="$(mktemp -d "${TMPDIR:-/tmp}/dotnative-pack.XXXXXX")"
trap 'rm -rf "$stamped"' EXIT
git clone --quiet --shared "$repo" "$stamped/src"
ln -s "$repo/native/core/target" "$stamped/src/native/core/target"
if [ -d "$repo/artifacts/renderers" ]; then
  mkdir -p "$stamped/src/artifacts"
  ln -s "$repo/artifacts/renderers" "$stamped/src/artifacts/renderers"
fi
python3 "$stamped/src/scripts/check-versions.py" --set "$version"
bash "$stamped/src/scripts/pack.sh" "$feed"
bash "$stamped/src/scripts/pack-plugins.sh" "$feed"
