#!/usr/bin/env bash
# Release gate: a clean app outside the repository installs the CLI and template
# from one feed, adds every plugin in scripts/plugin-set.txt twice and builds.
#
#   bash scripts/ci/plugin-consumer.sh <feed> [new-directory]
#
# Set DOTNATIVE_STANDALONE_FEED to a feed with DotNative.Permissions 0.1.0-preview.18
# and its SDK to also check that the CLI and the build reject the mixed graph.
# The scratch directory is kept only when you pass one.
set -euo pipefail
repo="$(cd -P "$(dirname "$0")/../.." && pwd -P)"
feed="$(cd "${1:?usage: plugin-consumer.sh <feed> [new-directory]}" && pwd -P)"
if [[ -n "${2:-}" ]]; then
  mkdir "$2"
  work="$(cd "$2" && pwd -P)"
else
  work="$(mktemp -d "${RUNNER_TEMP:-${TMPDIR:-/tmp}}/dotnative-plugin-consumer.XXXXXX")"
  work="$(cd "$work" && pwd -P)"
  trap 'rm -rf "$work"' EXIT
fi
export DOTNET_CLI_HOME="$work/home" NUGET_PACKAGES="$work/packages" NUGET_HTTP_CACHE_PATH="$work/http"
export DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1
unset NUGET_FALLBACK_PACKAGES DotNativeSourceRoot DOTNATIVE_PACKAGE_FEED

# One version per package ID and no dependency that the feed cannot satisfy itself.
python3 - "$feed" "$repo/scripts/plugin-set.txt" "$work" <<'PY'
import pathlib, sys, zipfile
from xml.etree import ElementTree
feed, pins, work = map(pathlib.Path, sys.argv[1:])
packages = {}
for path in sorted(feed.glob("DotNative*.nupkg")):
    with zipfile.ZipFile(path) as package:
        name, = [f for f in package.namelist() if f.endswith(".nuspec") and "/" not in f]
        spec = ElementTree.fromstring(package.read(name))
    id, version = spec.findtext(".//{*}id"), spec.findtext(".//{*}version")
    if id in packages:
        sys.exit(f"{id} has more than one version in {feed}")
    packages[id] = version, [(d.get("id"), d.get("version")) for d in spec.iterfind(".//{*}dependency")]
framework = packages["DotNative"][0]
plugins = [line.split()[0] for line in pins.read_text().splitlines() if line.strip() and line[0] != "#"]
for id in ("DotNative.App", "DotNative.Cli", "DotNative.Templates"):
    if packages.get(id, [None])[0] != framework:
        sys.exit(f"{id} does not match DotNative {framework}")
for id in plugins:
    if id not in packages:
        sys.exit(f"{id} is missing from {feed}. Run scripts/pack-plugins.sh.")
    if "DotNative" not in dict(packages[id][1]):
        sys.exit(f"{id} does not depend on the DotNative framework")
for id, (version, dependencies) in packages.items():
    for dependency, required in dependencies:
        if dependency == "DotNative.Plugins.Core":
            sys.exit(f"{id} uses the standalone plugin SDK")
        if dependency.startswith("DotNative") and packages.get(dependency, [None])[0] != required:
            sys.exit(f"{id} {version} needs {dependency} {required}, which is not in {feed}")
(work / "version").write_text(framework)
(work / "plugins").write_text("".join(f"{id}@{packages[id][0]}\n" for id in plugins))
PY
version="$(cat "$work/version")"
cat >"$work/nuget.config" <<XML
<configuration>
  <packageSources>
    <clear />
    <add key="candidate" value="$feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <fallbackPackageFolders><clear /></fallbackPackageFolders>
  <packageSourceMapping>
    <packageSource key="candidate">
      <package pattern="DotNative" />
      <package pattern="DotNative.*" />
    </packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
XML
cd "$work"
dotnet tool install DotNative.Cli --version "$version" --tool-path "$work/bin" --configfile "$work/nuget.config"
# Template installation does not apply package source mapping. Install the exact file.
dotnet new install "$feed/DotNative.Templates.$version.nupkg"
dotnet new dotnative -n FirstApp
cp -R FirstApp Mixed
cd FirstApp
dotnet build -c Release
add_all() {
  while read -r plugin; do
    "$work/bin/dotnative" plugin add "$plugin" </dev/null
  done <"$work/plugins"
}
add_all
cp App.cs "$work/App.before"
cp FirstApp.csproj "$work/FirstApp.before"
add_all
cmp App.cs "$work/App.before"
cmp FirstApp.csproj "$work/FirstApp.before"
dotnet build -c Release -t:Rebuild

# Version numbers cannot prove origin. Compare the restored archives with the feed.
python3 - "$feed" "$work" <<'PY'
import hashlib, json, pathlib, sys
feed, work = map(pathlib.Path, sys.argv[1:])
digest = lambda path: hashlib.sha256(path.read_bytes()).hexdigest()
available = {path.name.lower(): digest(path) for path in feed.glob("*.nupkg")}
libraries = json.loads(pathlib.Path("obj/project.assets.json").read_text())["libraries"]
restored = {k: v for k, v in libraries.items() if k.split("/")[0].startswith("DotNative")}
missing = [p for p in (work / "plugins").read_text().split() if p.replace("@", "/") not in restored]
if missing:
    sys.exit(f"Missing from the restored graph: {missing}")
assemblies = []
for key, library in sorted(restored.items()):
    if library["type"] != "package":
        sys.exit(f"{key} is a {library['type']}, expected a package")
    folder = work / "packages" / library["path"]
    archive, = folder.glob("*.nupkg")
    source = json.loads((folder / ".nupkg.metadata").read_text())["source"]
    if pathlib.Path(source).resolve() != feed or digest(archive) != available.get(archive.name.lower()):
        sys.exit(f"{key} did not come from {feed}: {source}")
    print(f"{key} sha256:{digest(archive)[:16]} from the candidate feed")
    assemblies += map(str, folder.glob("lib/net10.0/*.dll"))
(work / "assemblies").write_text("\n".join(assemblies) + "\n")
PY
assemblies=()
while read -r assembly; do assemblies+=("$assembly"); done <"$work/assemblies"
dotnet run --file "$repo/scripts/ci/check-type-ownership.cs" -- "${assemblies[@]}"

if [[ -n "${DOTNATIVE_STANDALONE_FEED:-}" ]]; then
  standalone="$(cd "$DOTNATIVE_STANDALONE_FEED" && pwd -P)"
  cd "$work/Mixed"
  cat >nuget.config <<XML
<configuration>
  <packageSources><add key="standalone" value="$standalone" /></packageSources>
  <packageSourceMapping>
    <packageSource key="standalone">
      <package pattern="DotNative.Permissions" />
      <package pattern="DotNative.Plugins.*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
XML
  find . -type f ! -path './obj/*' -exec shasum -a 256 {} + >"$work/mixed.before"
  if "$work/bin/dotnative" plugin add DotNative.Permissions@0.1.0-preview.18 \
    --registration DotNative.Permissions.AddPermissions >"$work/mixed.log" 2>&1; then
    echo "Expected the CLI to reject the standalone SDK" >&2
    exit 1
  fi
  grep -F DNPLUGIN003 "$work/mixed.log"
  shasum -a 256 --quiet -c "$work/mixed.before"
  find . -type f ! -path './obj/*' | wc -l | xargs test "$(wc -l <"$work/mixed.before")" -eq
  dotnet package add DotNative.Permissions --version 0.1.0-preview.18
  if dotnet build -c Release >"$work/mixed-build.log" 2>&1; then
    echo "Expected the build to reject the standalone SDK" >&2
    exit 1
  fi
  grep -m1 -F 'error DNPLUGIN003' "$work/mixed-build.log"
fi
echo "PASS clean plugin consumer with DotNative $version"
