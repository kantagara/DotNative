#!/usr/bin/env bash
# Run from repo root after publishing Studio for the current build host.
set -euo pipefail
dist="${2:-dist}"
python=python3
exe=DotNative.FniPreview
folder="$dist/DotNative.Studio/FniPreview"
case "$1" in
  osx-arm64) folder="$dist/DotNative.Studio.app/Contents/Resources/FniPreview" ;;
  linux-x64) ;;
  win-x64) python=python; exe+=.exe ;;
  *) exit 2 ;;
esac
dotnet tools/DotNative.Cli/bin/Release/net10.0/DotNative.Cli.dll restore --project Samples/FaliNamIgrac
dotnet build Samples/FaliNamIgrac/.dotnative/dependencies/DotNative.Localization/src/DotNative.Localization.Generator -c Release
cargo build --locked --release --manifest-path native/skia-layout/Cargo.toml
dotnet publish tools/DotNative.FniPreview -c Release -r "$1" --self-contained true -o "$folder"
"$python" tools/DotNative.FniPreview/smoke.py "$folder/$exe" --thumbnails
case "$1" in
  osx-arm64) codesign --force --sign - "$dist/DotNative.Studio.app" ;;
  linux-x64) tar -czf "$dist/DotNative.Studio-$1.tar.gz" -C "$dist" DotNative.Studio ;;
  win-x64) python -c 'import shutil,sys; shutil.make_archive(sys.argv[1]+"/DotNative.Studio-win-x64","zip",sys.argv[1],"DotNative.Studio")' "$dist" ;;
esac
