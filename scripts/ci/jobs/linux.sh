#!/usr/bin/env bash
# GTK renderer with real X11 mouse/keyboard and navigation timing (Linux host
# with libgtk-4-dev xvfb xauth dbus-x11 at-spi2-core python3-pyatspi python3-pil
# xdotool imagemagick installed).
source "$(dirname "$0")/_common.sh"
[[ "$(uname)" == Linux ]] || { echo "linux job requires Linux" >&2; exit 2; }
out="$ci_temp/gtk-input"
case "$(uname -m)" in aarch64 | arm64) rid=linux-arm64 ;; *) rid=linux-x64 ;; esac
renderer="${CARGO_TARGET_DIR:-native/core/target}/release/dotnative-desktop"
publish() {
  dotnet publish tools/DotNative.DevHost/DotNative.DevHost.csproj -c Release -r "$rid" --self-contained true \
    -p:DotNativeApp="$PWD/tests/native/$1" -p:DotNativeStartupType=InteractionApp.Program -p:DotNativePlatform=LINUX -o "$2"
}
step "Lint GTK renderer"
cargo clippy --locked --manifest-path native/core/Cargo.toml --features desktop,dev-host --all-targets -- -D warnings
step "Build GTK renderer and managed fixtures"
cargo build --locked --release --manifest-path native/core/Cargo.toml --features desktop,dev-host --bin dotnative-desktop
publish InteractionApp "$ci_temp/interaction-managed"
publish NavigationApp "$ci_temp/navigation-managed"
step "Preview handshake"
/usr/bin/python3 tests/native/preview-handshake.py --host "$ci_temp/interaction-managed/DotNative.DevHost" --platform LINUX --output "$out/handshake"
step "GTK system mouse/keyboard with pixel assertions"
bash tests/native/run-linux-interactions.sh "$renderer" "$ci_temp/interaction-managed" "$out"
step "Retained navigation timing"
xvfb-run -a dbus-run-session -- env GTK_A11Y=none GDK_BACKEND=x11 GSK_RENDERER=cairo python3 tests/native/run-navigation-timing.py LINUX \
  --native "$(cd "$(dirname "$renderer")" && pwd)/dotnative-desktop" --managed "$ci_temp/navigation-managed/DotNative.DevHost" \
  --hide-during-transition --output "$out/navigation"
