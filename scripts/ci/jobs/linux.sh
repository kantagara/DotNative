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
step "GTK window settings and checked menu updates"
xvfb-run -a dbus-run-session -- bash tests/native/desktop-menus/run.sh
step "GTK filtered open and Save As"
g++ -std=c++17 -Wno-deprecated-declarations -Inative/plugins/cpp tests/native/plugins/gtk-file-picker.cpp \
  $(pkg-config --cflags --libs gtk4) -o "$ci_temp/gtk-file-picker"
GSETTINGS_BACKEND=memory xvfb-run -a dbus-run-session -- "$ci_temp/gtk-file-picker"
step "Lint GTK renderer"
cargo clippy --locked --manifest-path native/core/Cargo.toml --features desktop,dev-host --all-targets -- -D warnings
step "Build GTK renderer and managed fixtures"
cargo build --locked --release --manifest-path native/core/Cargo.toml --features desktop,dev-host --bin dotnative-desktop
step "Direct renderer launch explains how to start an app without opening GTK"
status=0
env -u DOTNATIVE_PREVIEW_TOKEN -u DOTNATIVE_PREVIEW_PORT -u GIO_LAUNCHED_DESKTOP_FILE \
  timeout 5 "$renderer" 2>"$ci_temp/direct-launch.log" || status=$?
cat "$ci_temp/direct-launch.log"
[[ $status == 2 ]]
grep -Fq 'dotnet run' "$ci_temp/direct-launch.log"
grep -Fq '/tmp/dn-out/Counter/Counter' "$ci_temp/direct-launch.log"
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
