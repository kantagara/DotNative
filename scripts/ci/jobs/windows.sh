#!/usr/bin/env bash
# Windows engine and recycling contracts (Windows host only).
source "$(dirname "$0")/_common.sh"
case "$(uname -s)" in MINGW*|MSYS*|CYGWIN*) ;; *) echo "windows job requires Windows" >&2; exit 2 ;; esac
step "Engine tests";            cargo test --locked --manifest-path native/core/Cargo.toml --lib
step "Desktop + dev-host tests"; cargo test --locked --manifest-path native/core/Cargo.toml --features desktop,dev-host --lib
step "Lint desktop + dev-host";  cargo clippy --locked --manifest-path native/core/Cargo.toml --features desktop,dev-host -- -D warnings
