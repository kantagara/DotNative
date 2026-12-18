#!/bin/bash
# Release gate: instantiate the packed template outside the repository and build
# it purely from a local NuGet feed (no repository sources), as a user would.
#
#   bash scripts/ci/template-smoke.sh <feed-dir> ios|android|mac|linux
set -euo pipefail
repo="$(cd "$(dirname "$0")/../.." && pwd)"
feed="$(cd "${1:?usage: template-smoke.sh <feed-dir> ios|android|mac|linux}" && pwd)"
platform="${2:?usage: template-smoke.sh <feed-dir> ios|android|mac|linux}"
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
if [ "$platform" = linux ]; then
  # Keep the CLI, generated restore project and SDK cache outside the checkout.
  export HOME="$work/home" DOTNET_CLI_HOME="$work/home" XDG_DATA_HOME="$work/data"
  mkdir -p "$HOME/.nuget/NuGet" "$work/blocked"
  cp "$app/nuget.config" "$HOME/.nuget/NuGet/NuGet.Config"
  for tool in cargo rustc rustup clang; do
    printf '#!/bin/sh\necho "Unexpected tool: $0" >&2\nexit 1\n' > "$work/blocked/$tool"
    chmod +x "$work/blocked/$tool"
  done
  export PATH="$work/blocked:$PATH"
  cd "$app"
  dotnet tool exec "DotNative.Cli@$version" -- publish linux --runtime managed --project . --output "$work/out" | tee "$work/build.log"
  grep -q 'Using prebuilt .*libcore.so' "$work/build.log"
  test -x "$work/out/SmokeApp/SmokeApp"
  test -s "$work/out/SmokeApp/libcore.so"
elif [ "$platform" = mac ]; then
  bash "$app/Platform/Mac/run.sh" --build-only
  bundle="$app/obj/DotNative/Mac/SmokeApp.app"
  test -x "$bundle/Contents/MacOS/SmokeApp"
  codesign --verify --strict "$bundle"
  echo "Built and verified $bundle"
  cd "$app"
  out="$work/mac dist"
  dotnet tool exec "DotNative.Cli@$version" -- publish mac --output "$out"
  test -x "$out/SmokeApp"
  test "$(ls -A "$out")" = SmokeApp
  codesign --verify --strict "$out/SmokeApp"
  otool -L "$out/SmokeApp" | awk 'NR > 1 && $1 !~ /^\/(System\/Library|usr\/lib)\// { print; exit 1 }'
  echo "Verified standalone executable $out/SmokeApp"
  dotnet tool exec "DotNative.Cli@$version" -- publish --bundle --output "$out"
  codesign --verify --deep --strict "$out/SmokeApp.app"
  test -x "$out/SmokeApp.app/Contents/MacOS/SmokeApp"
else
  DOTNATIVE_MOBILE_OUTPUT="$work/build" bash "$repo/scripts/ci/build-mobile-app.sh" "$platform" "$app"
fi
