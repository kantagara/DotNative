#!/bin/bash
# Release gate: instantiate the packed template outside the repository and build
# it purely from a local NuGet feed (no repository sources), as a user would.
#
#   bash scripts/ci/template-smoke.sh <feed-dir> ios|android
set -euo pipefail
repo="$(cd "$(dirname "$0")/../.." && pwd)"
feed="$(cd "${1:?usage: template-smoke.sh <feed-dir> ios|android}" && pwd)"
platform="${2:?usage: template-smoke.sh <feed-dir> ios|android}"
version="$(python3 "$repo/scripts/check-versions.py" --print)"
work="$(mktemp -d "${RUNNER_TEMP:-${TMPDIR:-/tmp}}/dotnative-template-smoke.XXXXXX")"
trap 'rm -rf "$work"' EXIT

# Isolate the template hive and the NuGet cache so stale local packages with
# the same version cannot satisfy the restore.
hive="$work/hive"
export NUGET_PACKAGES="$work/nuget-packages"
app="$work/SmokeApp"
dotnet new install "$feed/DotNative.Templates.$version.nupkg" --debug:custom-hive "$hive"
dotnet new dotnative -n SmokeApp -o "$app" --bundleId com.example.smokeapp --debug:custom-hive "$hive"
cat > "$app/nuget.config" <<XML
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="$feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local">
      <package pattern="DotNative" />
      <package pattern="DotNative.*" />
    </packageSource>
    <packageSource key="nuget.org">
      <package pattern="*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
XML
DOTNATIVE_MOBILE_OUTPUT="$work/build" bash "$repo/scripts/ci/build-mobile-app.sh" "$platform" "$app"
