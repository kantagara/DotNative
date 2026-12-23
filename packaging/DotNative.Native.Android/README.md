# DotNative.Native.Android

DotNative Rust and JNI static library for Android. The package supplies `libcore.a` and MSBuild targets for
`linux-bionic-arm64` and, for phones with a 32-bit Android, `linux-bionic-arm`.

The [DotNative app template](https://www.nuget.org/packages/DotNative.Templates)
brings this package in through `DotNative.App`. Keep the native and managed
packages on the same release when setting versions explicitly.

The Android NativeAOT path is experimental. Use an ARM device or an ARM64 emulator and install the Android SDK, NDK and JDK 17.

See the [project quick start](https://github.com/kantagara/DotNative#quick-start)
for setup and run commands.
