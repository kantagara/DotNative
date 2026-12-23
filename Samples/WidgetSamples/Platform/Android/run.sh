#!/bin/bash
# run.sh [RID]: builds, installs and starts the app. linux-bionic-arm is for phones with a 32-bit Android.
set -euo pipefail
rid="${1:-linux-bionic-arm64}"
case "$rid" in
  linux-bionic-arm64) abi=arm64-v8a compiler=aarch64-linux-android30-clang triple=aarch64-linux-android ;;
  linux-bionic-arm) abi=armeabi-v7a compiler=armv7a-linux-androideabi30-clang triple=arm-linux-androideabi ;;
  *) echo "Unsupported Android runtime identifier: $rid" >&2; exit 1 ;;
esac
runner="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$runner/../.." && pwd)"
sdk="${ANDROID_HOME:-$HOME/Library/Android/sdk}"
ndk="${ANDROID_NDK_HOME:-$sdk/ndk/29.0.14206865}"
export PATH="$ndk/toolchains/llvm/prebuilt/darwin-x86_64/bin:$sdk/platform-tools:$PATH"
export ANDROID_HOME="$sdk"
out="$runner/obj/DotNative/native"
dotnet publish "$root/WidgetSamples.csproj" -c Release -r "$rid" -p:DisableUnsupportedError=true -p:IlcExportUnmanagedEntrypoints=true -p:CppLibCreator="$ndk/toolchains/llvm/prebuilt/darwin-x86_64/bin/llvm-ar" -o "$out"
mkdir -p "$runner/obj/DotNative/jniLibs/$abi"
python3 - "$out" "$ndk" "$runner/obj/DotNative/jniLibs/$abi/libdotnative.so" "$compiler" "$triple" <<'PY'
import pathlib,subprocess,sys
out,ndk,dest=map(pathlib.Path,sys.argv[1:4])
compiler,triple=sys.argv[4:]
toolchain=ndk/'toolchains/llvm/prebuilt/darwin-x86_64'
libs=sorted((out/'link-inputs').iterdir())
core=next(p for p in libs if p.name=='libcore.a')
exports=out/'android.exports'
# Keep runtime internals local, as the NativeAOT shared-library linker does.
exports.write_text('DOTNATIVE_1 { global: Java_com_dotnative_runtime_NativeHost_*; Java_com_dotnative_plugins_NativeChannels_*; local: *; };')
args=[str(toolchain/'bin'/compiler),'-shared','--unwindlib=none','-Wl,-z,max-page-size=16384','-Wl,-z,nostart-stop-gc','-Wl,--no-undefined','-Wl,--version-script='+str(exports),
      '-Wl,--whole-archive',str(out/'WidgetSamples.a'),str(core),'-Wl,--no-whole-archive']
args += ['-Wl,--start-group']+[str(p) for p in libs if p!=core]+['-Wl,--end-group']
sysroot=toolchain/'sysroot/usr/lib'/triple
args += [str(sysroot/'libc++_static.a'),str(sysroot/'libc++abi.a'),'-ldl','-lm','-llog','-landroid','-lz','-latomic','-o',str(dest)]
subprocess.run(args,check=True)
PY
(cd "$runner" && bash ./gradlew --console=plain -PdotNativeAbi="$abi" assembleDebug)
adb ${ANDROID_SERIAL:+-s "$ANDROID_SERIAL"} install -r "$runner/app/build/outputs/apk/debug/app-debug.apk"
adb ${ANDROID_SERIAL:+-s "$ANDROID_SERIAL"} shell am force-stop com.dotnative.widgetsamples
adb ${ANDROID_SERIAL:+-s "$ANDROID_SERIAL"} shell am start -n com.dotnative.widgetsamples/com.dotnative.runtime.NativeHost
