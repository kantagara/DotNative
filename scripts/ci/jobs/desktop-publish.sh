#!/usr/bin/env bash
# Published Windows/Linux applications: `dotnative publish` builds Counter,
# WidgetSamples and the plugin fixture as self-contained in-process NativeAOT
# applications, then each one is started on its own (no DevHost) and driven
# through the platform's accessibility tree.
#
# Linux needs libgtk-4-dev xvfb xauth dbus-x11 at-spi2-core python3-pyatspi
# xdotool imagemagick. Windows needs an MSVC developer environment (cl, lib)
# and an interactive desktop session.
source "$(dirname "$0")/_common.sh"
case "$(uname -s)" in
  Linux) platform=linux ;;
  MINGW* | MSYS* | CYGWIN*) platform=windows ;;
  *) echo "desktop-publish job requires Windows or Linux" >&2; exit 2 ;;
esac
if [[ $platform == windows ]]; then
  # In a developer environment rustc takes `link.exe` from PATH, where Git
  # Bash lists its coreutils `link` first. Put the MSVC tools ahead of it.
  command -v cl > /dev/null || { echo "cl.exe is not on PATH; run from an MSVC developer environment" >&2; exit 2; }
  PATH="$(dirname "$(command -v cl)"):$PATH"
  [[ -f "$(dirname "$(command -v cl)")/link.exe" ]] || { echo "MSVC link.exe is not next to cl.exe" >&2; exit 2; }
  # The MSVC developer environment exports Platform=x64, which MSBuild treats as a
  # global property and moves every .NET output to bin/x64/.
  unset Platform
fi
out="$ci_temp/desktop-publish"
rm -rf "$out"
mkdir -p "$out"
cli=(dotnet tools/DotNative.Cli/bin/Release/net10.0/DotNative.Cli.dll)
# Windows can list a Store stub named python3 that only prints a hint.
python=python3
python3 -c '' > /dev/null 2>&1 || python=python

step "Lint the in-process desktop core"
cargo clippy --locked --manifest-path native/core/Cargo.toml --features desktop,managed-host -- -D warnings

step "Build the CLI"
dotnet build tools/DotNative.Cli -c Release

smoke() { # name title [smoke options...]
  local name=$1 title=$2
  shift 2
  if [[ $platform == linux ]]; then
    bash tests/native/run-linux-standalone.sh "$out/$name/$title/$title" "$out/evidence/$name" "$title" "$@"
  else
    # Translate the shared option names to the PowerShell script's parameters.
    local arguments=()
    while [[ $# -gt 0 ]]; do
      case "$1" in
        --counter) arguments+=(-Counter); shift ;;
        --expect-label) arguments+=(-ExpectText "$2"); shift 2 ;;
        --tap) arguments+=(-Tap "$2"); shift 2 ;;
        --expect-after) arguments+=(-ExpectAfter "$2"); shift 2 ;;
        --expect-output) arguments+=(-ExpectOutput "$2"); shift 2 ;;
        --environment) arguments+=(-Environment "$2"); shift 2 ;;
        *) echo "unknown smoke option $1" >&2; exit 2 ;;
      esac
    done
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/native/windows-standalone-smoke.ps1 \
      -Executable "$out/$name/$title/$title.exe" -OutputDirectory "$out/evidence/$name" -Title "$title" "${arguments[@]}"
  fi
}

step "Publish and run Counter"
"${cli[@]}" publish "$platform" --project Samples/Counter --output "$out/counter"
smoke counter Counter --counter --expect-output DOTNATIVE_BINDINGS_PASS

if [[ $platform == windows ]]; then
  step "Verify self-extracting Counter in an empty folder"
  "${cli[@]}" publish --single-file --project Samples/Counter --output "$out/packaged"
  mkdir -p "$out/isolated"
  cp "$out/packaged/Counter.exe" "$out/isolated/"
  powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/native/windows-standalone-smoke.ps1 \
    -Executable "$out/isolated/Counter.exe" -OutputDirectory "$out/evidence/packaged" -Title Counter -SelfExtracting -Counter
elif command -v appimagetool >/dev/null; then
  step "Verify Counter AppImage without FUSE"
  APPIMAGE_EXTRACT_AND_RUN=1 "${cli[@]}" publish --appimage --project Samples/Counter --output "$out/packaged"
  (cd "$out/packaged" && ./Counter.AppImage --appimage-extract >/dev/null)
  bash tests/native/run-linux-standalone.sh "$out/packaged/squashfs-root/AppRun" "$out/evidence/packaged" Counter --counter
fi

step "Publish and run WidgetSamples (FilePicker native plugin linked in)"
"${cli[@]}" publish "$platform" --project Samples/WidgetSamples --output "$out/widgets"
# The shared cart state is C#; the button and label are native controls.
smoke widgets WidgetSamples --expect-label "Items in cart: 0" --tap "Add item" --expect-after "Items in cart: 1"

step "Publish and run the plugin fixture (C++ and C# plugins in-process)"
"$python" tests/native/stage-plugin-app.py "$out/plugin-app" --managed --desktop "$platform"
"${cli[@]}" publish "$platform" --project "$out/plugin-app" --output "$out/plugins"
smoke plugins InteractionApp --expect-output "PLUGIN_RESULT PASS"

step "Published folders"
du -sh "$out"/counter/Counter "$out"/widgets/WidgetSamples "$out"/plugins/InteractionApp
cat "$out"/evidence/*/PASS.txt
