#!/bin/bash
# Verify a released template from NuGet.org on Apple Silicon with .NET 10 and Xcode.
# Usage: scripts/ci/verify-public-mac.sh [0.1.0-rc.1]
# Optional upgrade in the same app: verify-public-mac.sh 0.1.0-rc.1 0.1.0-rc.2 bin/packages
# Set KEEP_WORK=1 to retain this run's isolated project, template hive and caches.
set -euo pipefail

version="${1:-$(python3 "$(dirname "$0")/../check-versions.py" --print)}"
semver='^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$'
if [[ $# -eq 2 || $# -gt 3 || ! "$version" =~ $semver || ($# -eq 3 && ! "${2:-}" =~ $semver) ]]; then
  echo "Usage: $0 [release-version [candidate-version local-feed]]" >&2
  exit 2
fi
if [[ "$(uname -sm)" != "Darwin arm64" ]]; then
  echo "Requires an Apple Silicon Mac." >&2
  exit 1
fi

if [[ $# -eq 3 ]]; then
  feed="$(cd "$3" && pwd -P)"
  test -f "$feed/DotNative.App.$2.nupkg" || { echo "Candidate not found in $feed" >&2; exit 1; }
fi
base="${RUNNER_TEMP:-${TMPDIR:-/tmp}}"
work="$(mktemp -d "${base%/}/dotnative-public-mac.XXXXXX")"
cleanup() {
  if [[ "${KEEP_WORK:-0}" != 1 ]]; then
    rm -rf "$work"
  fi
}
trap cleanup EXIT
echo "Scratch directory: $work"
cd "$work"
export DOTNET_CLI_HOME="$work/cli"
export DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
export NUGET_PACKAGES="$work/packages"
export NUGET_HTTP_CACHE_PATH="$work/http-cache"
export NUGET_SCRATCH="$work/nuget-scratch"
unset NUGET_FALLBACK_PACKAGES
hive="$work/hive"
app="$work/PublicMac"
cat > NuGet.Config <<'XML'
<configuration>
  <packageSources>
    <clear />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <fallbackPackageFolders><clear /></fallbackPackageFolders>
</configuration>
XML

sdk="$(dotnet --version | tail -n 1)"
echo "Verifying DotNative.Templates@$version with .NET SDK $sdk"
dotnet new install "DotNative.Templates@$version" --debug:custom-hive "$hive"
python3 - "$hive/packages.json" "$version" <<'PY'
import json
import sys

with open(sys.argv[1], encoding="utf-8-sig") as f:
    packages = json.load(f)["Packages"]
if not any(
    p["Details"]["PackageId"] == "DotNative.Templates"
    and p["Details"]["Version"] == sys.argv[2]
    and p["Details"]["NuGetSource"] == "https://api.nuget.org/v3/index.json"
    for p in packages
):
    sys.exit("Could not verify the requested template came from NuGet.org")
PY
dotnet new dotnative -n PublicMac -o "$app" --bundleId com.example.publicmac --debug:custom-hive "$hive"
cd "$app"
export RestoreConfigFile="$work/NuGet.Config"
verify_bundle() {
  local version="$1" source="$2"
  bash Platform/Mac/run.sh --build-only
  bundle="$app/obj/DotNative/Mac/PublicMac.app"
  binary="$bundle/Contents/MacOS/PublicMac"
  test -x "$binary"
  xcrun lipo -verify_arch arm64 "$binary"
  codesign --verify --strict "$bundle"

  python3 - "$version" "$bundle" "$binary" "$source" <<'PY'
import json
import os
import pathlib
import sys

version, bundle, binary, source = sys.argv[1:]
assets = json.loads(pathlib.Path("obj/project.assets.json").read_text())
packages = sorted(key for key in assets["libraries"] if key.lower().startswith("dotnative"))
if f"DotNative.App/{version}" not in packages or any(
    key.split("/")[-1] != version for key in packages
):
    sys.exit(f"Expected DotNative packages at {version}, got {packages}")
cache = pathlib.Path(os.environ["NUGET_PACKAGES"])
for key in packages:
    metadata = cache / assets["libraries"][key]["path"] / ".nupkg.metadata"
    if json.loads(metadata.read_text())["source"] != source:
        sys.exit(f"{key} did not come from {source}")
print(f"Restored from {source}:", ", ".join(packages))
# Logical file bytes, independent of APFS allocation and compression.
size = sum(p.stat().st_size for p in pathlib.Path(bundle).rglob("*") if p.is_file())
print(f"Signed Release bundle: {size:,} bytes ({size / 2**20:.2f} MiB)")
print(f"arm64 executable: {pathlib.Path(binary).stat().st_size:,} bytes")
print(f"Verified {bundle}")
PY
}

verify_bundle "$version" https://api.nuget.org/v3/index.json
if [[ $# -eq 3 ]]; then
  # Keep the existing app sources, generated platform runners and restore cache.
  python3 - "$version" "$2" "$feed" "$RestoreConfigFile" <<'PY'
import pathlib
import sys
import xml.etree.ElementTree as ET

old, new, feed, config = sys.argv[1:]
project = pathlib.Path("PublicMac.csproj")
text = project.read_text()
if f'Version="{old}"' not in text or old == new:
    sys.exit("Expected a version change in PublicMac.csproj")
project.write_text(text.replace(f'Version="{old}"', f'Version="{new}"')
                       .replace(f'DotNative.Cli@{old}', f'DotNative.Cli@{new}'))
tree = ET.parse(config)
ET.SubElement(tree.find("packageSources"), "add", key="candidate", value=feed)
mapping = ET.SubElement(tree.getroot(), "packageSourceMapping")
for key, patterns in [("candidate", ["DotNative", "DotNative.*"]), ("nuget.org", ["*"])]:
    source = ET.SubElement(mapping, "packageSource", key=key)
    for pattern in patterns:
        ET.SubElement(source, "package", pattern=pattern)
tree.write(config, encoding="utf-8")
PY
  verify_bundle "$2" "$feed"
fi
