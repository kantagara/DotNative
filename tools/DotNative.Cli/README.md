# DotNative CLI

Install the .NET tool to get the `dotnative` command. Requires the .NET 10 SDK.
The package includes versioned SDK sources and templates; a repository clone is
not required. Release packages restore prebuilt Rust renderers on demand.
The installed tool creates its versioned SDK cache on first use. Linux uses
`$XDG_DATA_HOME/DotNative/sdk` (default `~/.local/share/DotNative/sdk`), Windows
uses `%LOCALAPPDATA%\DotNative\sdk` and macOS uses `~/.dotnative/sdk`.
The cache directory need not exist yet. Its parent must be writable.

To build a local feed with prebuilt renderers, run these steps on the target
build host before packing the CLI. Replace the triple with your target.

```sh
bash scripts/build-renderers.sh aarch64-unknown-linux-gnu
python3 scripts/pack-renderers.py artifacts/cli-feed aarch64-unknown-linux-gnu
```

Configure the feed in your user NuGet sources so restores can resolve both
the tool and its runtime package. For source-only packs omit these steps in
a fresh checkout. The release workflow builds all eight targets.

Build and install from a local feed:

```sh
dotnet pack tools/DotNative.Cli -c Release -o artifacts/cli-feed
dotnet tool install --global DotNative.Cli --version 0.1.0-rc.5 \
  --add-source artifacts/cli-feed
dotnative --help
dotnative doctor
dotnative devices
dotnative plugin new --name Acme.Device --output ./Acme.Device
```

After publishing this version to a configured NuGet feed, the `--add-source`
argument is unnecessary. Packing/installing locally does not publish the package.
For a project-pinned install, create a .NET tool manifest and replace `--global`
with `--local`; run `dotnet tool restore` after cloning that application.

```sh
dotnative run mac --hot-reload --project ./MyApp
dotnative run windows --bindings --project ./MyApp
dotnative run linux --bindings --project ./MyApp
```

Android NativeAOT and the Skia renderer remain experimental; see the platform notes below.
On Windows and Linux, `run --bindings` builds and launches the same in-process
application that `publish` produces (see below); `run --hot-reload` still uses
the two-process development host (a development feature).
Installation requires the platform workloads and native toolchains for the target.
Running inside a DotNative checkout uses that
checkout's SDK sources, supporting framework development.

## Commands, help and diagnostics

`dotnative --help` lists the commands; `dotnative <command> --help` shows each
command's arguments, options and examples. Unknown, duplicated or incomplete
options fail with exit code 2 and a suggestion (`Unknown option '--bindigns' for
'run'. Did you mean --bindings?`). Options accept `--name value` or `--name=value`.
When a build tool fails, the error shows its complete command line with password,
token, secret and URL credentials redacted.

`dotnative doctor [ios|android|mac|windows|linux|all]` checks the .NET SDKs (and
`global.json`), .NET workloads, Rust and its cross targets, Xcode, command-line
tools and simulators, the Android SDK/NDK/JDK/adb devices, MSVC and the Windows
SDK, or GTK 4. Each problem includes a fix command. Errors (`✗`) block builds and
make the exit code 1; warnings (`!`) only affect some modes, such as a missing
workload that hot reload does not need. `--json` writes a machine-readable report.

## Generate bindings for a native core

Install Clang on PATH.

For automatic generation put `chat.h` in the app's `Cores/` folder and run
`dotnative run mac --bindings`. This selects library `chat` and class
`ChatNative` in the project's root namespace. Only top-level headers are
discovered. To keep an existing header in place, run these commands from
the app directory.

```sh
dotnative core add ../core/chat.h
dotnative core list
```

Commit the resulting `Cores/chat.core.json` registration. Use `--platform mac`
to restrict generation, or `--library`, `--class` and `--namespace` to
override the inferred names. The CLI leaves the project file unchanged.
Choose either automatic generation or the following manual commands.
Run these commands from the repository root to preview the C# declarations
for Cove's C header, write them to a generated file, then check for drift.

```sh
dotnative core inspect --header Samples/SharedCoreDemo/core/cove.h --library cove --namespace Demo --class CoveNative
dotnative core generate --header Samples/SharedCoreDemo/core/cove.h --library cove --namespace Demo --class CoveNative --output Demo/CoveNative.g.cs
dotnative core generate --header Samples/SharedCoreDemo/core/cove.h --library cove --namespace Demo --class CoveNative --output Demo/CoveNative.g.cs --check
```

Inspect prints only the generated C# to standard output. Generate creates
parent directories and updates the destination only when its contents change.
The path must end in `.g.cs`. The CLI refuses to replace symbolic links or files
missing this generator's marker. A missing or stale file fails `--check`
without writing. This checks generated source against the header. Test the
compiled library separately to verify its exports and behavior.

Enable `AllowUnsafeBlocks` in the consuming project. The generated class
contains low-level `LibraryImport` methods and sequential structs. Desktop and
manual generation require separate native packaging.

For Android and iOS bindings or mobile publish, place Cargo.toml next to
the registered header. After `dotnative core add ../trail/trail.h`, the next
mobile build compiles the sibling trail crate and generates `TrailNative`. Install the Rust
target for your device (`aarch64-linux-android` or `aarch64-apple-ios`) or
simulator (`aarch64-apple-ios-sim`). Managed Android packages a cdylib.
NativeAOT and iOS use a staticlib. Without a manifest, supply the compiled
library under the target triple next to the header, such as
`../trail/aarch64-apple-ios/libtrail.a`. See [mobile Rust integration](../../mintlify/core-interop.mdx).
Keep ownership, callback lifetime, cancellation and dispatch rules in the managed adapter.
See [Cove's managed adapter](../../Samples/SharedCoreDemo/dotnative-app/Core.cs).

## Repair missing dependencies

Run `dotnative doctor android --fix` to review supported repairs before applying
them. Use `--fix --yes` for unattended builds. Without approval a redirected
session only prints the plan. The CLI rechecks after installing missing .NET
workloads, Rust targets, Android platform tools or NDK, or Homebrew JDK 17.
It never runs instructions copied from a diagnostic. Manual steps such as Xcode
setup, selecting a JDK or installing a missing SDK manager remain in the report.

## Connect a plugin

From a template app run `dotnative plugin add ../Trail.Device`. This adds the
project reference, imports its native targets and calls `AddTrailDevice()` on
the application builder's services. A package can be specified as
`Package.Id@1.2.3`. For a nonstandard registration use
`--registration My.Namespace.AddMyService`. The command looks for one local
builder declaration in a top-level C# file. It restores packages and reverts
both edits if restore fails. Use a trusted plugin and inspect its registration
method before building. Repeating the command is safe.

## Publish on the current desktop

Omit the platform to target the current machine, e.g. `dotnative publish --project ./MyApp`.

## Publish one macOS executable

On an Apple Silicon Mac with Xcode and .NET 10, run:

```sh
dotnative publish mac --project ./MyApp
./MyApp/artifacts/publish/osx-arm64/MyApp
```

Use `--output ./dist` to write `./dist/MyApp`. The CLI links the AppKit runner,
NativeAOT archive, Rust core and static plugins into one ad-hoc signed executable.
The target Mac needs no .NET installation. This is a bare executable for local use.
It has no app bundle, Developer ID signature or notarization. Use `dotnative publish mac --bundle --icon Icon.png` for a Finder app.
The CLI also looks for `Platform/Mac/AppIcon.icns` or `AppIcon.png`. Bundle
metadata comes from ApplicationId, ApplicationTitle, ApplicationDisplayVersion,
ApplicationVersion and the optional Platform/Mac/Info.plist overlay. Both modes
currently require statically linked plugins without companion resources.

## Inspect a crash

On macOS use `dotnative crash Counter.ips --binary ./Counter` with the exact
unstripped ARM64 executable. The CLI checks the UUID and runs atos locally on
the faulting thread. NativeAOT names may be mangled. Managed errors crossing
the native boundary include the entry point and C# exception stack. On macOS
look in `~/Library/Logs/DotNative/`. No reports are uploaded.

## Publish a Windows or Linux application

```sh
dotnative publish windows --project ./MyApp
dotnative publish linux --project ./MyApp --arch arm64 --output ./dist
```

Use `dotnative publish windows --single-file` to distribute a self-extracting
EXE. A self-contained .NET launcher extracts the full payload to the user's
cache and waits for the WinUI child process. This trades size and initial
startup cost for one downloadable file. On Linux `--appimage` uses
`appimagetool` on PATH. GTK 4.8+ is still required on the destination.
Both options keep the runnable folder and replace the normal archive.

Options: `--project <dir or csproj>`, `--arch x64|arm64` (default: this machine's),
`--output <dir>` (default `<app>/artifacts/publish/<rid>`) and
`--runtime nativeaot|managed` (default NativeAOT).

The output is `<output>/<App>/` (the folder to ship), an archive beside it
(`<App>-win-arm64.zip` or `<App>-linux-x64.tar.gz` style) and `<output>/symbols/`
(PDBs, `.dbg` or an unstripped core; not shipped). On Windows the folder holds
`<App>.exe`, `core.dll`, `DotNative.WinUI.dll` and the self-contained Windows App
SDK files; on Linux it holds `<App>` and `libcore.so`. The application runs in one
process with no development host.

Build on the target operating system; cross-OS builds are not supported, and
`--arch` is limited to what that OS's toolchains can build (each architecture was
tested on a machine of that architecture). The CLI downloads the matching
`DotNative.Runtime.<target>` package once and verifies each binary against its
bundled SHA-256 digest. The release matrix covers Linux and Windows x64/ARM64,
Apple Silicon, iOS device and simulator ARM64, and Android ARM64. Preview,
managed and NativeAOT builds use separate artifacts. A checkout, a local CLI
pack without renderer manifests, or a statically linked desktop plugin requires
Rust 1.94.0. On Linux these builds also need GTK development files and pkg-config.
Linux preview uses GTK 4.8+. NativeAOT needs Clang and zlib development files.
Windows needs Visual Studio C++ Build Tools and the Windows SDK for WinUI.
Run `dotnative doctor` to check.

The output is unpackaged: no MSIX, installer, code signing, AppImage, Flatpak or
deb. CI uses X11. We also exercised Wayland on Hyprland. See [Windows and Linux desktop](../../docs/desktop-preview.md#publishing-a-standalone-application)
for target-machine requirements and limits.

## Xcode compatibility

Apple `--bindings` and `publish` builds resolve the toolchain before compiling.
The CLI reads the Xcode version the installed .NET Apple SDK pack was built for
(`_RecommendedXcodeVersion` in the pack's `Microsoft.<platform>.Sdk.Versions.props`)
and compares it with the selected Xcode (`xcode-select -p`/`DEVELOPER_DIR`) and the
installed ones (Spotlight and `/Applications/Xcode*.app`):

| Found | Result |
| --- | --- |
| Same major.minor | Used for this build via `DEVELOPER_DIR`; `xcode-select` is untouched |
| Only newer | Builds with `-p:ValidateXcodeVersion=false` and one warning with fixes |
| Only older / none | Fails before compiling, naming the Xcode to install |

Release publishing and `--strict-xcode` require the exact version. Choose an Xcode
with `--xcode <path>`, `DOTNATIVE_XCODE` or `<DotNativeXcode>`; make strictness the
project default with `<DotNativeStrictXcode>true</DotNativeStrictXcode>` or
`DOTNATIVE_STRICT_XCODE=1`. Detection runs once per invocation. A missing workload
is reported with the exact install command, using `sudo` only when the .NET
directory is not writable, plus a user-owned SDK alternative passed with `--dotnet`.

## Application runtime

Application builds can select either NativeAOT or a packaged managed .NET
runtime. The native renderer is the same in both cases. Managed builds preserve
assemblies and enable System.Text.Json reflection; they can also reference
reflection-based serializers such as Newtonsoft.Json without requiring the
application to use the framework's serializer.

```sh
dotnative run mac --project ./MyApp --runtime managed
dotnative run ios --project ./MyApp --runtime managed --device <simulator-UDID>
dotnative run android --project ./MyApp --runtime managed --device emulator-5554
dotnative run windows --project ./MyApp --runtime managed
dotnative run linux --project ./MyApp --runtime nativeaot --build-only
```

The project can set the default instead:

```xml
<PropertyGroup>
  <DotNativeRuntime>managed</DotNativeRuntime>
</PropertyGroup>
```

Precedence is `--runtime`, then the evaluated `DotNativeRuntime` property, then
an explicitly configured `PublishAot` property. If none is specified, NativeAOT
remains the default. Outputs for the two runtimes use separate directories.
The native Windows renderer still has its own NativeAOT build; selecting managed
changes the application host, where application dependencies execute.

The macOS, iOS and Android deployment paths remain experimental. Windows and Linux
use the host shown in the last row:

| Platform | Managed application runtime | Assembly preservation |
| --- | --- | --- |
| macOS | CoreCLR, packaged by the macOS SDK | `TrimMode=copy` |
| iOS | Mono; interpreter enabled for dynamic managed code | `TrimMode=copy` |
| Android | Mono, packaged by the Android SDK | Trimming and profiled AOT disabled |
| Windows / Linux | Self-contained CoreCLR development host (`--hot-reload`), or CoreCLR application with `publish --runtime managed` | `PublishTrimmed=false` |

Apple and Android builds currently target ARM64 and require an Apple Silicon
build host with the .NET 10 platform workloads. They use an in-process callback
bridge, not the hot-reload server. The application starts after the .NET runtime
registers a versioned callback table with Rust; UI, channels, lifecycle and
accessibility continue through the existing native renderer. NativeAOT builds
retain their direct C entry points.

For a connected physical iPhone, select its ID from `dotnative devices` and
supply signing configuration:

```sh
dotnative run ios --project ./MyApp --runtime managed \
  --device <device-ID> --team <Apple-Team-ID>
```

`DOTNATIVE_APPLE_TEAM` can supply the team instead. The Apple SDK handles
provisioning and signing. Simulator and device builds are separate targets;
iOS uses Mono/interpreter rather than unrestricted native JIT. Hot reload
remains a separate development command.

Build-only checks produced Counter managed bundles for macOS and iOS Simulator.
Physical iPhone signing and on-device startup have not been validated. A
packaged application's Newtonsoft.Json usage has not been validated yet.

## Hot reload updates (development host)

The managed preview references and builds the application's `.csproj`. It loads
its compiled entry point instead of compiling application source inside DevHost.
Compiler settings, managed resources and project/package references remain part
of the application's build. Preview outputs are isolated from release outputs;
the preview disables AOT and preserves the project's Directory.Build imports.
During design-time evaluation, outer multi-target nodes retain build dependencies
but do not claim assembly references. Their inner target-framework nodes retain
normal compiler references, so the SDK watcher can resolve the metadata graph.


`run --hot-reload` supervises its managed host and native renderer:

- If the SDK reports unmatched project/metadata references, the supervisor announces a rebuild fallback and relaunches with hot reload disabled. Subsequent source edits rebuild and relaunch the preview rather than depending on inconsistent metadata. The original SDK warnings remain visible. Restart the CLI to retry hot reload after correcting the graph or updating the SDK.
- Ordinary C# edits with a consistent metadata graph use `dotnet watch` hot reload and retain the running application's state.
- Unsupported managed edits restart the host automatically. The supervisor then rebuilds/relaunches the native preview so it reconnects to the new host.
- Changes to native sources, SDK templates, resources, project files, build configuration and referenced project inputs trigger a rebuild after saves settle. Generated `bin`, `obj`, `target`, `build` and package/tool caches are excluded.
- Each launch has a build ID. `[preview] Displayed build …, managed update …` is emitted only after the native renderer acknowledges the corresponding command frame. Compilation or connection alone does not mark a revision displayed.
- A failed session gets one recovery attempt per source revision. Repeated failure or a failed build waits for a source edit, keeping diagnostics visible instead of repeatedly restarting. Ctrl+C stops owned processes.

A restart recreates in-memory application state. Native build tools remain required.
The supervisor watches the application, resolved project-reference directories and
SDK inputs. NuGet native inputs are rediscovered after restoring changed project
configuration; installed packages are treated as immutable.

## Native build reuse

Swift plugin objects, desktop plugin archives and signed Apple preview bundles
are reused only when source contents, compiler identity, SDK inputs, build
configuration and output contents match their recorded fingerprints. Removed
sources invalidate the cache. Failed builds never update its stamp. Cargo,
Gradle and Xcode retain their own incremental build behavior. Android staging
preserves unchanged inputs and removes obsolete plugin sources. Device installs
are skipped only when the same product is recorded and the app is still installed.

Delete the app's preview output directory to force a complete native rebuild.
Managed source changes continue to use hot reload. Restart diagnostics include
the SDK reason or edited file and explicitly report that in-memory state resets.
Expected termination of owned processes is not reported as a crash; compiler,
signing, connection and unexpected simulator failures remain visible.

## Develop a plugin

```sh
dotnative plugin new --name Acme.Device --output ./Acme.Device
dotnative plugin run ios --project ./Acme.Device
dotnative plugin run android --project ./Acme.Device --device emulator-5554
```

A native scaffold registers one hand-written (untyped) channel handler per platform.
For a typed channel, declare the contract in C# and generate the native protocols:

```sh
dotnative plugin generate --project ./Acme.Device
dotnative plugin generate --project ./Acme.Device --check   # CI: write nothing, exit 1 if stale
```

`plugin generate` reads the `[NativeChannel]` / `[NativeCallback]` interfaces, their records
and enums from the project's C# sources, reports `DNCH` contract errors and writes
`Platform/{iOS,Mac}/<Plugin>.Contracts.g.swift`, `Platform/Android/<Plugin>.Contracts.g.kt`,
`Platform/{Windows,Linux}/<Plugin>.Contracts.g.hpp` (for the directories that exist) and
`dotnative/contracts.lock`. `--project` is a plugin directory or `.csproj` (default: the current
directory). Builds fail with `DNCH100` while the lock is stale. See
[plugin authoring](../../docs/plugin-authoring.md#write-a-typed-channel) and
[plugin channels](../../docs/plugin-channels.md).

Every new scaffold includes `example/`, a service registered with `Add...`,
constructor injection and a button calling its native API. `plugin run` forwards
the selected device/team to the ordinary app runner. Managed native scaffolds
select bindings mode, with the same platform limitations as `run --bindings`.
Plugin sources exclude the example from compilation and packaging. Git ignores
`dotnative.local.props`; copied projects use the versioned package reference or
a developer's own source override.

## Portable dependencies

`dotnative restore --project ./MyApp` reads `dotnative.dependencies.props` and
clones its HTTPS `DotNativeDependency` repositories at their full pinned commit
SHA into `.dotnative/dependencies/`. Existing checkouts at another revision are
reported for manual resolution; the command never resets or overwrites local
work. It then restores the application's NuGet dependencies.

Keep dependency roots relative to that file. Import an ignored
`dotnative.local.props` for optional development checkouts. Both installed CLI
payloads and a source CLI invoked from the app directory resolve their SDK root.

## Apple preview Info.plist

An app may provide `Platform/iOS/Info.plist` or `Platform/Mac/Info.plist` as a
plist dictionary overlay. The preview merges its entries into the generated
bundle plist, including camera/photo permission descriptions and URL schemes.
Bundle identity, executable and version keys remain generated by the CLI;
overriding them produces a diagnostic. Changes to the overlay rebuild the
native preview bundle.


Dependency manifests accept published version tags such as `Revision="v0.1.0-preview.1"`
as well as legacy 40-character commit IDs. `dotnative restore --project <path>` resolves
lightweight and annotated tags from the HTTPS Git repository and checks out their
commit. Existing checkouts must match the resolved version; local changes are preserved.
Missing tags and mismatched existing checkouts stop restoration rather than silently
switching dependency versions. GitHub release `.nupkg` assets are separate from this
source-tag restoration workflow.

## UI renderer choice

Run `dotnative renderers` for the current choices and availability:

- **DotNative Native** uses platform controls and is the default.
- **DotNative Skia** draws the same component tree through SkiaSharp. It is currently
  an experimental renderer; application hosts
  for `run`, mobile accessibility and embedded native plugin views are not ready.

Store the default in the app project:

```xml
<DotNativeRenderer>native</DotNativeRenderer>
```

Override it for one invocation with `--renderer native|skia`, for example
`dotnative run ios --bindings --project MyApp --renderer native`.
Imports and MSBuild conditions participate in project selection. Unsupported Skia
hosts fail before building; they never silently fall back to native.
`--runtime managed|nativeaot` controls .NET execution separately.

New projects expose the same choice through
`dotnet new dotnative -n MyApp --renderer native|skia` (default: native). Choosing Skia
records intent; it does not bypass the current host availability checks.

## Local MCP server

In an MCP client, configure an installed development build of the CLI with an explicit app path.

```json
{
  "mcpServers": {
    "dotnative": {
      "command": "dotnative",
      "args": ["mcp", "--project", "/path/to/MyApp"]
    }
  }
}
```

The client starts one stdio subprocess. There is no HTTP listener. Select a directory with one project or a specific .csproj when launching. Tools cannot change the project path.

- `project_info` reads literal XML declarations. It skips imported properties, builds and restore.
- `list_devices` runs local discovery tools and returns identifiers and names. This can start the Android SDK's adb daemon.
- `doctor` checks the host, optionally by platform. Repairs are unavailable.

Use trusted clients and local toolchains. Diagnostic results can include paths and device names. No project code or shell commands can be submitted as tool arguments. To run from source, build the CLI and use `dotnet` with the absolute path of its DLL before `mcp`.
