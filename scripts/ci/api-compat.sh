#!/usr/bin/env bash
# Check the public managed libraries against the last released NuGet packages.
set -euo pipefail
cd "$(dirname "$0")/../.."
baseline="${1:-$(python3 scripts/check-versions.py --print)}"
output=$(mktemp -d)
trap 'rm -rf "$output"' EXIT
for project in src/DotNative plugins/DotNative.FilePicker plugins/DotNative.DeviceInfo; do
  echo "Checking ${project##*/} against $baseline"
  dotnet pack "$project" -c Release -o "$output" \
    -p:EnablePackageValidation=true -p:PackageValidationBaselineVersion="$baseline"
done
