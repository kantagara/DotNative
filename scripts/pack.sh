#!/bin/bash
# Packs every DotNative NuGet package from already-built Rust core archives
# (native/core/target/<triple>/release/libcore.a) and verifies the layout.
# Used by scripts/pack-local.sh and .github/workflows/release.yml.
#
#   bash scripts/pack.sh [feed-dir]        # default: bin/packages
#   bash scripts/pack.sh --list            # print the packable projects
set -euo pipefail
# NuGet must see the same physical path for the pack entry point and transitive
# ProjectReferences, including workspaces reached through /tmp on macOS.
repo="$(cd -P "$(dirname "$0")/.." && pwd -P)"

projects=(
  packaging/DotNative.Native.Mac/DotNative.Native.Mac.csproj
  packaging/DotNative.Native.Android/DotNative.Native.Android.csproj
  src/DotNative/DotNative.csproj
  packaging/DotNative.Native.iOS/DotNative.Native.iOS.csproj
  packaging/DotNative.Essentials/DotNative.Essentials.csproj
  packaging/DotNative.App/DotNative.App.csproj
  plugins/DotNative.DeviceInfo/DotNative.DeviceInfo.csproj
  plugins/DotNative.FilePicker/DotNative.FilePicker.csproj
  tools/DotNative.Cli/DotNative.Cli.csproj
  templates/DotNative.Templates.csproj
)
if [ "${1:-}" = --list ]; then
  printf '%s\n' "${projects[@]}"
  exit 0
fi

feed="$(mkdir -p "${1:-${DOTNATIVE_PACKAGE_FEED:-$repo/bin/packages}}" && cd "${1:-${DOTNATIVE_PACKAGE_FEED:-$repo/bin/packages}}" && pwd)"
for project in "${projects[@]}"; do
  dotnet pack "$repo/$project" -c Release -o "$feed"
done
DOTNATIVE_PACKAGE_FEED="$feed" python3 "$repo/scripts/verify-packages.py"
