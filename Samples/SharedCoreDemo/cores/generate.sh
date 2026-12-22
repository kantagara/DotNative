#!/usr/bin/env bash
# Refresh the portable checked-in projections for builds without Clang.
set -euo pipefail
cd "$(dirname "$0")/../../.."
sample=Samples/SharedCoreDemo
dotnet build tools/DotNative.Cli -c Release
generate() {
  dotnet tools/DotNative.Cli/bin/Release/net10.0/DotNative.Cli.dll core generate \
    --header "$sample/core/cove.h" --namespace SharedCoreDemo --class CoveNative \
    --library "$1" --output "$sample/bindings/$2.g.cs" "${@:3}"
}
generate cove CoveNative "$@"
generate __Internal CoveNative.Internal "$@"
