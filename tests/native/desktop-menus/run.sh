#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/../../.."
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
tests=tests/native/desktop-menus
case "$(uname)" in
  Darwin)
    cc -c "$tests/transport.c" -o "$tmp/transport.o"
    swiftc native/plugins/apple/PluginChannels.swift native/plugins/desktop/DesktopMenu.swift \
      "$tests/main.swift" "$tmp/transport.o" -o "$tmp/menu"
    "$tmp/menu"
    ;;
  Linux)
    cc -c "$tests/transport.c" -o "$tmp/transport.o"
    ${CXX:-g++} -std=c++17 -Inative/plugins/cpp "$tests/menu.cpp" \
      native/plugins/desktop/DesktopMenu.cpp "$tmp/transport.o" $(pkg-config --cflags --libs gtk4) -o "$tmp/menu"
    GTK_A11Y=test GSK_RENDERER=cairo "$tmp/menu"
    ;;
  *) echo "Requires macOS or Linux with a graphical session" >&2; exit 1 ;;
esac
