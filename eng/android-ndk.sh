#!/bin/bash
# Sourced by build scripts: resolves the Android NDK and exports Cargo linkers
# for every Android target DotNative builds. Works on macOS (Apple silicon and
# Intel) and Linux x86_64 hosts.
#
# Resolution order:
#   ANDROID_NDK_HOME / ANDROID_NDK_ROOT
#   $ANDROID_HOME/ndk/$DOTNATIVE_NDK_VERSION   (default: the tested 29.0.14206865)
#   newest side-by-side NDK under $ANDROID_HOME/ndk
# DOTNATIVE_ANDROID_API selects the clang wrapper API level (default 30 = minSdk).

dotnative_android_ndk() {
  local sdk="${ANDROID_HOME:-${ANDROID_SDK_ROOT:-$HOME/Library/Android/sdk}}"
  local preferred="${DOTNATIVE_NDK_VERSION:-29.0.14206865}"
  local ndk="${ANDROID_NDK_HOME:-${ANDROID_NDK_ROOT:-}}"
  if [ -z "$ndk" ]; then
    if [ -d "$sdk/ndk/$preferred" ]; then
      ndk="$sdk/ndk/$preferred"
    elif [ -d "$sdk/ndk" ]; then
      ndk="$(find "$sdk/ndk" -mindepth 1 -maxdepth 1 -type d | sort -t. -k1,1n -k2,2n -k3,3n | tail -1)"
    fi
  fi
  if [ -z "$ndk" ] || [ ! -d "$ndk/toolchains/llvm/prebuilt" ]; then
    echo "Android NDK not found. Set ANDROID_NDK_HOME or install one with: sdkmanager 'ndk;$preferred'" >&2
    return 1
  fi

  # NDK ships one prebuilt toolchain per host OS. macOS binaries are universal
  # (arm64 + x86_64) but live in darwin-x86_64.
  local host
  case "$(uname -s)" in
    Darwin) host=darwin-x86_64 ;;
    Linux)
      host=linux-x86_64
      if [ "$(uname -m)" != x86_64 ]; then
        echo "Warning: the Android NDK only ships x86_64 Linux toolchains; this $(uname -m) host needs emulation." >&2
      fi
      ;;
    MINGW* | MSYS* | CYGWIN*) host=windows-x86_64 ;;
    *) echo "Unsupported Android build host: $(uname -s)" >&2; return 1 ;;
  esac
  local toolchain="$ndk/toolchains/llvm/prebuilt/$host"
  if [ ! -d "$toolchain" ]; then
    echo "NDK at $ndk has no $host toolchain." >&2
    return 1
  fi

  local api="${DOTNATIVE_ANDROID_API:-30}"
  export ANDROID_NDK_HOME="$ndk"
  export DOTNATIVE_NDK_TOOLCHAIN="$toolchain"
  export CARGO_TARGET_AARCH64_LINUX_ANDROID_LINKER="$toolchain/bin/aarch64-linux-android$api-clang"
  export CARGO_TARGET_X86_64_LINUX_ANDROID_LINKER="$toolchain/bin/x86_64-linux-android$api-clang"
  export CARGO_TARGET_ARMV7_LINUX_ANDROIDEABI_LINKER="$toolchain/bin/armv7a-linux-androideabi$api-clang"
  # For crates that compile C through the cc crate.
  export CC_aarch64_linux_android="$CARGO_TARGET_AARCH64_LINUX_ANDROID_LINKER"
  export CC_x86_64_linux_android="$CARGO_TARGET_X86_64_LINUX_ANDROID_LINKER"
  export CC_armv7_linux_androideabi="$CARGO_TARGET_ARMV7_LINUX_ANDROIDEABI_LINKER"
  export AR_armv7_linux_androideabi="$toolchain/bin/llvm-ar"
  export AR_aarch64_linux_android="$toolchain/bin/llvm-ar"
  export AR_x86_64_linux_android="$toolchain/bin/llvm-ar"
}
