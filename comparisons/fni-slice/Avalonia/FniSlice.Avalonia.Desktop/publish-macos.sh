#!/bin/bash
# Publishes the macOS head (NativeAOT, osx-arm64) and wraps it into bin/app/FNI Slice.app.
set -euo pipefail
export DOTNET_ROOT=~/.dotnet PATH=~/.dotnet:$PATH
cd "$(dirname "$0")"
OUT=bin/publish
APP="bin/app/FNI Slice.app"
rm -rf "$OUT" "$APP"
dotnet publish FniSlice.Avalonia.Desktop.csproj -c Release -r osx-arm64 -o "$OUT"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp Info.plist "$APP/Contents/Info.plist"
# Executable plus native dylibs; skip debug symbols.
cp -R "$OUT"/. "$APP/Contents/MacOS/"
rm -rf "$APP/Contents/MacOS"/*.dSYM "$APP/Contents/MacOS"/*.pdb
codesign --force --deep --sign - "$APP"
echo "$APP"
