#!/bin/bash
# Regenerates dotnative/contracts.lock of this test project (and, once native emitters write files
# for platform directories that exist here, those files too). Run from anywhere.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
repo="$(cd "$here/../.." && pwd)"
dotnet run --project "$repo/tools/DotNative.Cli" -- plugin generate --project "$here"
