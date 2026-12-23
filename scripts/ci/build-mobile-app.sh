#!/bin/bash
# Build-only mobile check used by CI: compiles a DotNative app (default: the
# template-parity Samples/Counter, developed against source) for the iOS
# Simulator or Android without installing or launching it.
#
#   bash scripts/ci/build-mobile-app.sh ios [app-dir]
#   bash scripts/ci/build-mobile-app.sh android [app-dir] [linux-bionic-arm64|linux-bionic-arm]
#
# Mirrors Platform/{iOS,Android}/run.sh minus device steps, with host
# detection for the Android NDK (eng/android-ndk.sh).
set -euo pipefail
repo="$(cd "$(dirname "$0")/../.." && pwd)"
platform="${1:?usage: build-mobile-app.sh ios|android [app-dir] [android-rid]}"
app="$(cd "${2:-$repo/Samples/Counter}" && pwd)"
project="$(find "$app" -maxdepth 1 -name '*.csproj' | head -1)"
name="$(basename "$project" .csproj)"
output="${DOTNATIVE_MOBILE_OUTPUT:-$app/obj/DotNative/ci}"

case "$platform" in
  ios)
    # Runner.xcodeproj invokes Platform/iOS/build-managed.sh, which publishes the
    # NativeAOT static library (and the Rust core via eng/build-core.sh).
    xcodebuild -project "$app/Platform/iOS/Runner.xcodeproj" -scheme Runner \
      -configuration Debug -sdk iphonesimulator \
      -destination 'generic/platform=iOS Simulator' \
      -derivedDataPath "$output/xcode" CODE_SIGNING_ALLOWED=NO build
    product="$(find "$output/xcode/Build/Products/Debug-iphonesimulator" -maxdepth 1 -name '*.app' | head -1)"
    test -n "$product" && test -d "$product"
    echo "Built $product"
    ;;
  android)
    # shellcheck source=eng/android-ndk.sh
    source "$repo/eng/android-ndk.sh"
    dotnative_android_ndk
    # ILCompiler's link probe runs plain `clang -fuse-ld=lld`: use the NDK's.
    export PATH="$DOTNATIVE_NDK_TOOLCHAIN/bin:$PATH"
    runner="$app/Platform/Android"
    native="$runner/obj/DotNative/native"
    rid="${3:-linux-bionic-arm64}"
    case "$rid" in
      linux-bionic-arm64) abi=arm64-v8a compiler=aarch64-linux-android30-clang triple=aarch64-linux-android ;;
      linux-bionic-arm) abi=armeabi-v7a compiler=armv7a-linux-androideabi30-clang triple=arm-linux-androideabi ;;
      *) echo "Unsupported Android runtime identifier: $rid" >&2; exit 2 ;;
    esac
    jni="$runner/obj/DotNative/jniLibs/$abi"
    dotnet publish "$project" -c Release -r "$rid" \
      -p:DisableUnsupportedError=true -p:IlcExportUnmanagedEntrypoints=true \
      -p:CppLibCreator="$DOTNATIVE_NDK_TOOLCHAIN/bin/llvm-ar" -o "$native"
    mkdir -p "$jni"
    python3 - "$native" "$DOTNATIVE_NDK_TOOLCHAIN" "$jni/libdotnative.so" "$name" "$compiler" "$triple" <<'PY'
import pathlib, subprocess, sys
out, toolchain, dest = map(pathlib.Path, sys.argv[1:4])
name, compiler, triple = sys.argv[4:]
libs = sorted((out / 'link-inputs').iterdir())
core = next(p for p in libs if p.name == 'libcore.a')
exports = out / 'android.exports'
exports.write_text('DOTNATIVE_1 { global: Java_com_dotnative_runtime_NativeHost_*; Java_com_dotnative_plugins_NativeChannels_*; local: *; };')
sysroot = toolchain / 'sysroot/usr/lib' / triple
args = [str(toolchain / 'bin' / compiler), '-shared', '--unwindlib=none',
        '-Wl,-z,max-page-size=16384', '-Wl,-z,nostart-stop-gc', '-Wl,--no-undefined',
        '-Wl,--version-script=' + str(exports),
        '-Wl,--whole-archive', str(out / f'{name}.a'), str(core), '-Wl,--no-whole-archive']
args += ['-Wl,--start-group'] + [str(p) for p in libs if p != core] + ['-Wl,--end-group']
args += [str(sysroot / 'libc++_static.a'), str(sysroot / 'libc++abi.a'),
         '-ldl', '-lm', '-llog', '-landroid', '-lz', '-latomic', '-o', str(dest)]
subprocess.run(args, check=True)
PY
    # Maven Central answers shared CI IPs with HTTP 429 under load; retry
    # with backoff (Gradle keeps what it already resolved).
    for attempt in 1 2 3; do
      (cd "$runner" && bash ./gradlew --console=plain --no-daemon -PdotNativeAbi="$abi" assembleDebug) && break
      [ "$attempt" = 3 ] && exit 1
      echo "Gradle build failed (attempt $attempt); retrying in $((attempt * 30))s" >&2
      sleep $((attempt * 30))
    done
    apk="$runner/app/build/outputs/apk/debug/app-debug.apk"
    test -f "$apk"
    echo "Built $apk"
    ;;
  *)
    echo "Unknown platform: $platform (ios|android)" >&2
    exit 2
    ;;
esac
