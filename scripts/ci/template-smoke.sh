#!/bin/bash
# Release gate: instantiate the packed template outside the repository and build
# it purely from a local NuGet feed (no repository sources), as a user would.
#
#   bash scripts/ci/template-smoke.sh <feed-dir> ios|android|mac|linux|windows
set -euo pipefail
repo="$(cd "$(dirname "$0")/../.." && pwd)"
feed="$(cd "${1:?usage: template-smoke.sh <feed-dir> ios|android|mac|linux|windows}" && pwd)"
platform="${2:?usage: template-smoke.sh <feed-dir> ios|android|mac|linux|windows}"
python=python3
if [ "$platform" = windows ]; then
  python=python
  # Git Bash paths embedded in XML are not converted by MSYS.
  feed="$(cygpath -am "$feed")"
  RUNNER_TEMP="$(cygpath -au "${RUNNER_TEMP:-${TMPDIR:-/tmp}}")"
fi
version="$("$python" "$repo/scripts/check-versions.py" --print)"
work="$(mktemp -d "${RUNNER_TEMP:-${TMPDIR:-/tmp}}/dotnative-template-smoke.XXXXXX")"
if [ "$platform" = windows ]; then work="$(cygpath -am "$work")"; fi
trap 'rm -rf "$work"' EXIT

# Isolate the template hive and the NuGet cache so stale local packages with
# the same version cannot satisfy the restore.
hive="$work/hive"
export NUGET_PACKAGES="$work/nuget-packages" NUGET_HTTP_CACHE_PATH="$work/http-cache"
export DOTNET_CLI_HOME="$work/cli-home"
unset NUGET_FALLBACK_PACKAGES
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
  <fallbackPackageFolders><clear /></fallbackPackageFolders>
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
# Install the packed CLI once. A global tool or a cached public build cannot
# supply the candidate. Install FilePicker through the same CLI as a user.
# The desktop prebuilt-only publish must stay free of native plugin compiler inputs.
# Exercise the installer in a separate copy there.
consumer="$app"
if [ "$platform" = linux ] || [ "$platform" = windows ]; then
  consumer="$work/PluginConsumer"
  cp -R "$app" "$consumer"
fi
cd "$consumer"
dotnet tool install DotNative.Cli --version "$version" --tool-path "$work/tools" \
  --configfile "$consumer/nuget.config"
cli="$work/tools/dotnative"
if [ "$platform" = windows ]; then cli="$cli.exe"; fi
add_picker() {
  "$cli" plugin add "DotNative.FilePicker@$version" --project .
}
add_picker
cp App.cs "$work/before.cs"
cp SmokeApp.csproj "$work/before.csproj"
add_picker
cmp App.cs "$work/before.cs"
cmp SmokeApp.csproj "$work/before.csproj"
grep -Fq 'builder.Services.AddFilePicker();' App.cs
"$python" - "$feed" "$version" <<'PYTHON'
import json, os, pathlib, sys
feed = pathlib.Path(sys.argv[1]).resolve()
assets = json.loads(pathlib.Path("obj/project.assets.json").read_text())
libraries = {k: v for k, v in assets["libraries"].items() if k.startswith("DotNative")}
for package in ("DotNative", "DotNative.FilePicker"):
    if f"{package}/{sys.argv[2]}" not in libraries:
        sys.exit(f"Missing candidate package {package}")
for name, entry in libraries.items():
    if entry["type"] != "package" or name.split("/")[-1] != sys.argv[2]:
        sys.exit(f"Unexpected project or version {name}")
    metadata = pathlib.Path(os.environ["NUGET_PACKAGES"]) / entry["path"] / ".nupkg.metadata"
    if pathlib.Path(json.loads(metadata.read_text())["source"]).resolve() != feed:
        sys.exit(f"{name} was not restored from {feed}")
print("Verified candidate plugin and runtime:", ", ".join(sorted(libraries)))
PYTHON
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
  "$cli" publish linux --runtime managed --project . --output "$work/out" | tee "$work/build.log"
  # The first invocation must create the XDG cache outside the generated project.
  test ! -e "$app/DotNative/sdk"
  test -n "$(find "$XDG_DATA_HOME/DotNative/sdk" -name libcore.so -print -quit)"
  grep -q 'Using prebuilt .*libcore.so' "$work/build.log"
  test -x "$work/out/SmokeApp/SmokeApp"
  test -s "$work/out/SmokeApp/libcore.so"
elif [ "$platform" = windows ]; then
  # The renderer restore project is created in TEMP, outside the application.
  mkdir -p "$work/restore"
  cp "$app/nuget.config" "$work/restore/NuGet.Config"
  export TEMP="$(cygpath -aw "$work/restore")"
  export TMP="$TEMP"
  cd "$app"
  # Even x64 runners must classify Windows ARM64 as desktop before the
  # SDK computes apphost settings. Mobile NativeAOT defaults suppress the exe.
  for rid in win-x64 win-arm64; do
    host=$(dotnet msbuild SmokeApp.csproj -nologo -p:RuntimeIdentifier="$rid" -getProperty:_DesktopHost | tr -d '\r')
    test "$host" = windows
  done
  "$cli" publish windows --runtime managed --project . --output "$work/out" | tee "$work/build.log"
  grep -q 'Using prebuilt .*core.dll' "$work/build.log"
  for file in SmokeApp.exe core.dll DotNative.WinUI.dll; do
    test -s "$work/out/SmokeApp/$file"
  done
elif [ "$platform" = mac ]; then
  bash "$app/Platform/Mac/run.sh" --build-only
  bundle="$app/obj/DotNative/Mac/SmokeApp.app"
  test -x "$bundle/Contents/MacOS/SmokeApp"
  codesign --verify --strict "$bundle"
  echo "Built and verified $bundle"
  cd "$app"
  out="$work/mac dist"
  "$cli" publish mac --output "$out"
  test -x "$out/SmokeApp"
  test "$(ls -A "$out")" = SmokeApp
  codesign --verify --strict "$out/SmokeApp"
  otool -L "$out/SmokeApp" | awk 'NR > 1 && $1 !~ /^\/(System\/Library|usr\/lib)\// { print; exit 1 }'
  echo "Verified standalone executable $out/SmokeApp"
  "$cli" publish --bundle --output "$out"
  codesign --verify --deep --strict "$out/SmokeApp.app"
  test -x "$out/SmokeApp.app/Contents/MacOS/SmokeApp"
else
  DOTNATIVE_MOBILE_OUTPUT="$work/build" bash "$repo/scripts/ci/build-mobile-app.sh" "$platform" "$app"
fi
