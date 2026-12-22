#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
mkdir -p "$2"
out=$(cd "$2" && pwd)
case "$1" in
  go)
    cd go
    CGO_ENABLED=1 go build -trimpath -buildmode=c-archive -o "$out/libcove.a" .
    ;;
  cpp)
    include=${ICU_INCLUDE:-$(brew --prefix icu4c)/include}
    clang++ -std=c++17 -O3 -I"$include" -c cpp/core.cpp -o "$out/core.o"
    ar rcs "$out/libcove.a" "$out/core.o"
    ;;
  *) exit 2 ;;
esac
