#!/usr/bin/env bash
# Usage: run-linux-standalone.sh EXECUTABLE OUTPUT_DIRECTORY TITLE [smoke options...]
# Runs linux-standalone-smoke.py for a published application in its own
# X11/AT-SPI session. Options are passed through (--counter, --expect-label, --tap,
# --expect-after, --expect-output).
set -euo pipefail
if [[ $# -lt 3 ]]; then
    echo "Usage: $0 EXECUTABLE OUTPUT_DIRECTORY TITLE [--counter] [--expect-label TEXT] [--tap NAME] [--expect-after TEXT] [--expect-output TEXT]" >&2
    exit 2
fi
executable=$(realpath "$1")
mkdir -p "$2"
output=$(realpath "$2")
title=$3
shift 3
script_directory="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
# xdotool probes the window tree while GTK is opening its display. If it
# disconnects as the last X client, a server reset can interrupt GTK setup.
# xvfb-run still tears down the private server when this test exits.
exec xvfb-run -a -s '-noreset -screen 0 1200x1000x24' dbus-run-session -- \
    env GTK_A11Y=atspi GDK_BACKEND=x11 GSK_RENDERER=cairo LANG=C.UTF-8 \
    /usr/bin/python3 "$script_directory/linux-standalone-smoke.py" \
    --executable "$executable" --output "$output" --title "$title" "$@"
