#!/usr/bin/env bash
# Build the guide's source in a clean template. Pass a local RC7 template package
# and optionally a NuGet config for unpublished candidate dependencies.
set -euo pipefail
root=$(cd "$(dirname "$0")/../.." && pwd)
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
cp "$root/global.json" "$tmp/"
if [[ -n "${2:-}" ]]; then cp "$2" "$tmp/NuGet.Config"; fi
dotnet new install "${1:-DotNative.Templates}" --debug:custom-hive "$tmp/hive"
cd "$tmp"
dotnet new dotnative -n Cove --bundleId dev.dotnative.cove --debug:custom-hive "$tmp/hive"
cp -R "$root/Samples/Cove/App.cs" "$root/Samples/Cove/Art" Cove/
cd Cove
python3 - "$root/docs/cove.md" <<'PY'
from pathlib import Path
import sys
guide = Path(sys.argv[1]).read_text()
item = guide.split('```xml\n')[1].split('```')[0]
assert 'LogicalName="Cove.Art.%(Filename)%(Extension)"' in item
project = Path('Cove.csproj')
project.write_text(project.read_text().replace('</Project>', item + '</Project>'))
assert {p.stem for p in Path('Art').glob('*.png')} == {'night','dusk', *(f'friend{i}' for i in range(5))}
if 'Version="0.1.0-rc.6"' in project.read_text():
    source = Path('App.cs')
    source.write_text(source.read_text().replace('EndTolerance = 40,', ''))
PY
dotnet build -c Release -r osx-arm64
