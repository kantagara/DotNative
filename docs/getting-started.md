# First desktop application

## Create an app on Windows or Linux

Use the .NET 10 SDK and the published preview template. For the default
counter the CLI downloads the matching renderer from NuGet. No Rust install
or source checkout is required. On Windows x64 install Visual Studio Build
Tools with **Desktop development with C++** and the Windows SDK. On Ubuntu
24.04 install `libgtk-4-1` and use a graphical session. If the Linux data
directory is missing, run `mkdir -p "${XDG_DATA_HOME:-$HOME/.local/share}"`.

```sh
dotnet new install DotNative.Templates@0.1.0-rc.6
dotnet new dotnative -n MyApp
cd MyApp
dotnet run
```

Click **Increment** and **Reset**. The count should change from 0 to 1 and
back to 0. Close the window to stop hot reload. To distribute the app,
see [standalone publishing](desktop-preview.md#publishing-a-standalone-application).

On Apple Silicon with Xcode, use the same template and run
`dotnet run -r osx-arm64` for the macOS app. Plain `dotnet run` on the Mac
targets a booted iOS Simulator.

## Run the repository samples

The following commands build from source. Clone the public snapshot first.

```sh
git clone --branch v0.1.0-rc.6 https://github.com/kantagara/DotNative.git
cd DotNative
```

The remaining commands run from the root of the DotNative checkout.
Start with Counter, then try WidgetSamples for navigation and plugins.

## Shared prerequisites

- Git; the .NET **10** SDK on PATH (`dotnet --list-sdks`). The CLI, the framework
  and the test executables all target `net10.0`.
- Rust **1.94.0**, including Cargo. After cloning, select it for this checkout:

```sh
rustup toolchain install 1.94.0 --profile minimal --component rustfmt
rustup override set 1.94.0
```

No local NuGet feed or globally installed `dotnative` tool is required for the
repository CLI paths below. An internet connection is needed for initial restores.

Check the machine before the first build. `doctor` reports each SDK, workload and
native toolchain with a fix command, and exits non-zero only on blocking issues:

```sh
dotnet run --project tools/DotNative.Cli -- doctor          # every platform this host builds
dotnet run --project tools/DotNative.Cli -- doctor ios      # one platform; add --json for CI
```

## macOS (Apple Silicon)

Install Xcode, select it with `xcode-select`, and complete its first-launch setup.
The hot-reload path uses AppKit, the macOS SDK and the managed development host;
it does not require .NET Apple workloads.

```sh
dotnet run --project tools/DotNative.Cli -- run mac --hot-reload --project Samples/Counter
```

An AppKit window should show `Count: 0`. Increment should change it to 1; Reset
should return it to 0. Edit a text literal in `Samples/Counter/App.cs` and save to
try supported hot-reload edits. Changes to startup or native code require a restart.

For native navigation and plugins, replace `Samples/Counter` with
`Samples/WidgetSamples`. Intel Mac is not part of this preview's verified run path.

## Windows (x64)

Install Visual Studio 2022 Build Tools with **Desktop development with C++**, an
MSVC toolset and the Windows SDK. Run from an **x64 Native Tools Command Prompt**
so NativeAOT and native plugin compilation can find the compiler/linker. Install
the Rust MSVC toolchain, not the GNU toolchain.

```powershell
dotnet run --project tools/DotNative.Cli -- run windows --hot-reload --project Samples/Counter
```

The CLI builds the Rust renderer, the C# development host and the NativeAOT WinUI
renderer for the entire UI, including its Windows App SDK runtime. Keep their output files
together. Windows ARM64 is a separate build target; x64 execution under emulation
is not proof of a fully native ARM64 build.

## Ubuntu 24.04 (GTK4)

Install the shared prerequisites above, plus:

```sh
sudo apt-get update
sudo apt-get install -y build-essential pkg-config libgtk-4-dev clang zlib1g-dev
dotnet run --project tools/DotNative.Cli -- run linux --hot-reload --project Samples/Counter
```

Run inside a graphical desktop session. This uses GTK4 on both GNOME and other
desktops; it does not switch to Qt on KDE. Other distributions need equivalent
GTK4 development packages (GTK 4.8 or newer).

## Publish a standalone desktop app

On Windows/Linux, use the same native build prerequisites and:

```sh
dotnet run --project tools/DotNative.Cli -- run windows --bindings --project Samples/WidgetSamples --build-only
# On Linux, replace windows with linux. Omit --build-only to launch.
```

This builds the single-process application, the same one that
`dotnative publish windows|linux` produces (NativeAOT executable plus the Rust
core as a shared library). Output is under
`artifacts/bindings-integration/desktop/<platform>/WidgetSamples`. To produce a
folder and archive to ship, run
`dotnet run --project tools/DotNative.Cli -- publish windows --project Samples/WidgetSamples`
(or `linux`); the output is unpackaged, with no installer or signing. See
[Windows and Linux desktop](desktop-preview.md#publishing-a-standalone-application).

Apple/Android SDK-binding builds have additional workload/version requirements.
Use the dedicated [bindings guide](platform-bindings.md); do not install those
workloads merely to run the desktop hot-reload quickstart.

### Xcode and .NET Apple workload versions

Each .NET Apple workload is built against one Xcode release (for example, .NET for
macOS 26.5 expects Xcode 26.6). Before an Apple `--bindings` or `publish` build the
CLI reads that requirement from the installed SDK pack and chooses an Xcode:

- An installed Xcode with the same major.minor version is used for that build only,
  through `DEVELOPER_DIR`. Your global `xcode-select` choice is never changed.
- If only a newer Xcode is installed, the build continues with
  `ValidateXcodeVersion=false` and prints one warning explaining how to install the
  matching Xcode or update the workload. Do not set `ValidateXcodeVersion` yourself.
- An older Xcode, or no Xcode, fails before compilation with the exact fix.
- Release publishing always requires the exact Xcode.

Overrides: `--xcode /Applications/Xcode-26.6.app` (or `DOTNATIVE_XCODE`, or the
project property `<DotNativeXcode>`), and `--strict-xcode` (or
`DOTNATIVE_STRICT_XCODE=1`, or `<DotNativeStrictXcode>true</DotNativeStrictXcode>`)
to fail instead of building with a newer Xcode.

A missing workload (`NETSDK1147`) is reported with the exact command, such as
`sudo dotnet workload install macos`. `sudo` is only suggested when the .NET
installation is not writable by you; without admin rights, install a user-owned SDK
with `dotnet-install.sh --install-dir ~/.dotnet`, add the workload there, and pass
`--dotnet ~/.dotnet/dotnet`.

## Troubleshooting

- `global.json` pins the SDK; if `dotnet` does not resolve it, install the .NET 10 SDK
  version listed there.
- Close a previous preview before starting another for the same platform. The CLI
  refuses to take over a port held by another process.
- A native compile error needs the platform SDK/compiler, not another NuGet feed.
- Run `dotnet run --project tools/DotNative.Cli -- doctor` to check toolchains, and
  `... -- devices` to inspect detected targets.
- Every command has `--help`; unknown or misspelled options are rejected with a
  suggestion instead of being ignored.
- A failed tool invocation prints its complete command line (credentials redacted).
  Include it and the first failing build error in an issue.
