#!/usr/bin/env bash
# Local offline demo. Never embed an existing LAN room key in this archive.
set -euo pipefail
cd "$(dirname "$0")/../.."
unset COVE_KEY COVE_SERVER COVE_NAME COVE_TRACE COVE_WORKLOAD COVE_CORE
sample=Samples/SharedCoreDemo
dotnet run --project tools/DotNative.Cli -- run mac --bindings --build-only --project "$sample/dotnative-app"
python3 "$sample/check-package.py" mac
root=artifacts/bindings-integration/build/macos/SharedCoreDemo/bin/Release/net10.0-macos/osx-arm64
tmp=$(mktemp -d "$root/.package.XXXXXX")
trap 'rm -rf "$tmp"' EXIT
ditto -c -k --keepParent "$root/SharedCoreDemo.app" "$tmp/Cove-mac-arm64.zip"
ditto -x -k "$tmp/Cove-mac-arm64.zip" "$tmp/unpacked"
codesign --verify --strict --deep "$tmp/unpacked/SharedCoreDemo.app"
mv "$tmp/Cove-mac-arm64.zip" "$root/"
echo "$root/Cove-mac-arm64.zip"
