#!/usr/bin/env bash
# Interactive loopback demo. The Mac app and the terminal each own a Rust worker.
set -euo pipefail
cd "$(dirname "$0")/../.."
sample=Samples/SharedCoreDemo
source "$sample/live-tests/room.sh" shared
COVE_NAME=Mac dotnet run --project tools/DotNative.Cli -- run mac --bindings --build-only --project "$sample/dotnative-app"
python3 "$sample/check-package.py" mac
COVE_NAME=Relay cargo build -q --locked --manifest-path "$sample/Cargo.toml" -p cove-cli --features cove/live
artifacts/bindings-integration/build/macos/SharedCoreDemo/bin/Release/net10.0-macos/osx-arm64/SharedCoreDemo.app/Contents/MacOS/SharedCoreDemo >"$tmp/app.log" &
app=$!
echo 'When Online, type "send 0 Hello from Rust!" and reply in Cove. Type "quit" to end the room.'
"$sample/target/debug/cove-cli"
