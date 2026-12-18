#!/bin/bash
# Generates CycloneDX JSON SBOMs for every packable .NET project and for the
# Rust core crates. Tools are pinned and installed into a private tool path.
#
#   bash scripts/sbom.sh <output-dir>
set -euo pipefail
repo="$(cd "$(dirname "$0")/.." && pwd)"
out="$(mkdir -p "${1:?usage: sbom.sh <output-dir>}" && cd "$1" && pwd)"
tools="${DOTNATIVE_SBOM_TOOLS:-$repo/artifacts/sbom-tools}"
cyclonedx_dotnet=6.3.2
cyclonedx_cargo=0.5.10
version="$(python3 "$repo/scripts/check-versions.py" --print)"

if [ ! -x "$tools/dotnet-CycloneDX" ]; then
  dotnet tool install CycloneDX --version "$cyclonedx_dotnet" --tool-path "$tools"
fi
if ! command -v cargo-cyclonedx >/dev/null && [ ! -x "$tools/bin/cargo-cyclonedx" ]; then
  cargo install --locked "cargo-cyclonedx@$cyclonedx_cargo" --root "$tools"
fi
export PATH="$tools/bin:$PATH"

while read -r project; do
  name="$(basename "$project" .csproj)"
  if [ "$name" = DotNative.Templates ]; then
    continue # content-only template package; its app depends on DotNative.App
  fi
  "$tools/dotnet-CycloneDX" "$repo/$project" -o "$out" -fn "$name.cdx.json" -F Json \
    -sn "$name" -sv "$version" -st Library -t
done < <(bash "$repo/scripts/pack.sh" --list)

for crate in core skia-layout; do
  cargo cyclonedx --manifest-path "$repo/native/$crate/Cargo.toml" --format json \
    --spec-version 1.5 --all-features --override-filename "dotnative-$crate.cdx"
  mv "$repo/native/$crate/dotnative-$crate.cdx.json" "$out/"
done
ls -1 "$out"
