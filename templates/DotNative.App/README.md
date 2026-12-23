# AppName

Start in `App.cs`. Register services in `Main()` before calling
`builder.Build().Run<App>()`. Edit the UI in `Build()`.
Optional native code lives under `Platform/iOS/`, `Platform/Android/`,
`Platform/Mac/`, `Platform/Windows/` and `Platform/Linux/`.

## Windows and Linux desktop

Install .NET 10. On Windows x64, install Visual Studio C++ Build Tools and a
Windows SDK. On Linux, use a graphical desktop with GTK 4.8 or newer.
Static C++ plugins require Rust 1.94.0 and the platform development tools.

From the generated project directory, run `dotnet run`. The first run
downloads the matching DotNative CLI and its prebuilt Rust renderer from NuGet. The CLI starts WinUI 3 on Windows or GTK 4 on Linux. Edit App.cs
to try hot reload. `dotnet run` is the development mode (renderer and managed
host as two processes). To build a standalone, unpackaged application folder, run
`dotnet tool exec DotNative.Cli@0.1.0-rc.7 -- publish windows|linux --project .`;
see `Platform/Windows/README.md` and `Platform/Linux/README.md`. There is no
installer or code signing.

## Run on an Apple Silicon development Mac

```sh
dotnet run                                      # booted iOS Simulator
dotnet run -- <UDID>                             # specific iOS Simulator
dotnet run -r osx-arm64                          # native AppKit window
dotnet run -r linux-bionic-arm64 -p:DisableUnsupportedError=true  # Android emulator
```

The Android emulator must already be booted. Install Android SDK 36, JDK 17 and
NDK 29.0.14206865; override ANDROID_HOME and ANDROID_NDK_HOME for other locations.
The Android NativeAOT route is experimental. This preview supports ARM64 only.
Xcode is required for iOS and Mac.

The Apple and Android runners use the DotNative.App NuGet package.
The framework's source repository has local packaging instructions in templates/README.md.

## Ownership

For Apple and Android targets, the csproj references DotNative.App, which supplies managed bootstrap, the UI
thread dispatcher, native archives, and the first-party Essentials bundle.
The generated entry point under `obj` invokes `AppName.App.Main()`.
To move startup into another class, change `DotNativeStartupType` in the project file. Main is public, static and parameterless, returning void or Task. The native runner invokes it on the UI thread. There is no separate C# platform
project or required solution file.

Platform/iOS/Runner/main.m belongs to the Xcode Runner target. It creates the window,
mounts DotNative, and drives the event loop. Open Platform/iOS/Runner.xcodeproj to
customize native startup or configure device signing. Mac uses an AppKit runner;
Android uses a Gradle Activity with native Android controls and JNI.

Native buttons enqueue stable node IDs. C# invokes the current callback, rebuilds
when State changes, and sends a binary diff. The counter supports Increment and
Reset. Text, focus, switch and slider events are also supported.

## Platform-specific C#

Root C# files are shared. Optional C# files under Platform/iOS/, Platform/Android/,
Platform/Mac/, Platform/Windows/ or Platform/Linux/ compile only for that target. Use DOTNATIVE_IOS,
DOTNATIVE_ANDROID, DOTNATIVE_MACOS, DOTNATIVE_WINDOWS, DOTNATIVE_LINUX and DOTNATIVE_SIMULATOR for
small conditional branches. These app symbols do not recompile prebuilt plugin DLLs.

See Platform/iOS/README.md for optional LibraryImport/DllImport C ABI calls.
