#!/usr/bin/env bash
set -euo pipefail
repo_root="$(cd "$(dirname "$0")/../.." && pwd)"
cd "$repo_root"
if [[ "$(uname -s)" != Darwin ]]; then
  echo 'The interactive comparison host currently requires macOS.' >&2
  exit 1
fi
cargo build --locked --manifest-path native/core/Cargo.toml
cargo build --locked --manifest-path native/skia-layout/Cargo.toml
mkdir -p artifacts
clang -fobjc-arc -Wall -Wextra -Werror -Wno-unused-parameter -dynamiclib \
  tools/DotNative.RendererCompare/MacComparison.m -framework AppKit -framework CoreGraphics \
  -o artifacts/libdotnative_compare.dylib
dotnet build tools/DotNative.RendererCompare -v q
bundle="$repo_root/artifacts/renderer-compare/FaliNamIgrac-Renderers.app"
mkdir -p "$bundle/Contents/MacOS"
cp -R tools/DotNative.RendererCompare/bin/Debug/net10.0/. "$bundle/Contents/MacOS/"
cat > "$bundle/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>CFBundleExecutable</key><string>DotNative.RendererCompare</string>
<key>CFBundleIdentifier</key><string>org.dotnative.renderercompare</string>
<key>CFBundleName</key><string>FaliNamIgrac Renderers</string>
<key>CFBundlePackageType</key><string>APPL</string>
<key>NSHighResolutionCapable</key><true/>
</dict></plist>
PLIST
codesign --force --deep --sign - "$bundle"
exec "$bundle/Contents/MacOS/DotNative.RendererCompare" "$@"
