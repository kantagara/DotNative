#!/usr/bin/env bash
# Build each ABI separately. Never ship the dev-host transport as a release core.
set -euo pipefail
cd "$(dirname "$0")/.."
target=${1:?expected Rust target}
out="artifacts/renderers/$target"
mkdir -p "$out"
unset DOTNATIVE_PLUGIN_ARCHIVE
export CARGO_PROFILE_RELEASE_DEBUG=0 CARGO_PROFILE_RELEASE_STRIP=debuginfo
build() {
  local crate=$1 file=$2 name=$3
  shift 3
  cargo build --locked --release --manifest-path "native/$crate/Cargo.toml" --target "$target" "$@"
  cp "native/$crate/target/$target/release/$file" "$out/$name"
}
case "$target" in
  *-windows-msvc|*-linux-gnu)
    exe= core=libcore.so
    if [[ $target == *-windows-msvc ]]; then exe=.exe; core=core.dll; fi
    build core "dotnative-desktop$exe" "dotnative-desktop$exe" --features desktop,dev-host --bin dotnative-desktop
    if [[ $target == *-windows-msvc ]]; then
      export RUSTFLAGS="-C target-feature=+crt-static"
    fi
    build core "$core" "$core" --features desktop,managed-host --lib
    ;;
  *-apple-*|*-linux-android)
    ext=a
    if [[ $target == *-linux-android ]]; then
      source eng/android-ndk.sh
      dotnative_android_ndk
      ext=so
    fi
    # Keep the original native/core/target release archives for DotNative.Native.*.
    export CARGO_TARGET_DIR="$PWD/artifacts/renderer-build"
    for mode in dev-host managed-host native; do
      args=(--lib)
      file=libcore.a
      if [[ $mode != native ]]; then args=(--features "$mode"); file="libcore.$ext"; fi
      cargo build --locked --release --manifest-path native/core/Cargo.toml --target "$target" "${args[@]}"
      cp "$CARGO_TARGET_DIR/$target/release/$file" "$out/$mode.${file##*.}"
    done
    cargo build --locked --release --manifest-path native/skia-layout/Cargo.toml --target "$target" --lib --features managed-host
    cp "$CARGO_TARGET_DIR/$target/release/libdotnative_skia_layout.$ext" "$out/skia.$ext"
    if [[ $ext == so ]]; then
      mv "$out/managed-host.so" "$out/libcore.so"
      mv "$out/skia.so" "$out/libdotnative_skia_layout.so"
    fi
    ;;
  *) exit 2 ;;
esac
