#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
case "$(uname -s)" in
  Darwin) library=libcove.dylib ;;
  Linux) library=libcove.so ;;
  *) echo 'Run on macOS or Linux' >&2; exit 1 ;;
esac
sample=.
source live-tests/room.sh isolated
export COVE_NAME=Smoke
cargo build --locked -q -p cove --features live
dotnet build live-tests/Live.csproj -c Release --artifacts-path "$tmp/artifacts" -o "$tmp/app" --nologo
cp "$tmp/target/debug/$library" "$tmp/app/"
dotnet "$tmp/app/Live.dll"
