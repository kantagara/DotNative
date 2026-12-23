#!/usr/bin/env bash
# Optional arguments: RC7 template nupkg and a NuGet.Config for the candidate feed.
set -euo pipefail
root=$(cd "$(dirname "$0")/../.." && pwd)
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
cp "$root/global.json" "$tmp/"
if [[ -n "${2:-}" ]]; then cp "$2" "$tmp/NuGet.Config"; fi
python3 "$root/web/package-cove.py" "${@:1:1}"
cd "$tmp"
unzip -q "$root/web/public/cove/Cove.zip"
cd Cove
cmp App.cs "$root/Samples/Cove/App.cs"
diff -qr Art "$root/Samples/Cove/Art"
dotnet build -c Release -r osx-arm64
