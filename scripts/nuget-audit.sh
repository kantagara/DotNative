#!/bin/bash
# NuGet vulnerability audit that fails on any advisory (NU1901-NU1904).
# Restores with the runtime identifiers apps actually publish for, so the
# SDK-selected NativeAOT ILCompiler and runtime packs are audited too; a plain
# restore never downloads them.
set -euo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
cd "$repo"
audit=(-p:NuGetAudit=true -p:NuGetAuditMode=all -p:NuGetAuditLevel=low
  "-p:WarningsAsErrors=NU1901%3BNU1902%3BNU1903%3BNU1904")

while read -r project; do
  dotnet restore "$project" "${audit[@]}"
done < <(bash scripts/pack.sh --list)
for project in tests/DotNative.Tests tests/DotNative.Cli.Tests tests/DotNative.Contracts.Tests tests/DotNative.Contracts.IntegrationTests tools/DotNative.DevHost; do
  dotnet restore "$project" "${audit[@]}"
done
# NativeAOT app restores (template-parity sample) for every mobile/desktop RID.
for rid in iossimulator-arm64 ios-arm64 osx-arm64 linux-bionic-arm64 linux-bionic-arm; do
  dotnet restore Samples/Counter/Counter.csproj -p:RuntimeIdentifier="$rid" "${audit[@]}"
done
dotnet restore tools/DotNative.DevHost/DotNative.DevHost.csproj -r linux-x64 -p:PublishAot=true "${audit[@]}"
echo "PASS NuGet audit: no known vulnerable packages"
