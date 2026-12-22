# DotNative

**Developer preview · [0.1.0-rc.5 on NuGet](https://www.nuget.org/packages/DotNative/0.1.0-rc.5)**

APIs and platform coverage can change.

**Write UI in C# for Windows, Linux, macOS, iOS and Android.**
DotNative uses a Rust layout engine and native controls from WinUI 3, GTK 4,
AppKit, UIKit and Android Views.

[Documentation](https://docs.dotnative.dev) · [Quickstart](https://docs.dotnative.dev/quickstart) · [Interactive gallery](https://docs.dotnative.dev/gallery)

```csharp
public sealed class Counter : Component
{
    private readonly State<int> _count = new(0);

    public override Element Build() =>
        new VStack(
            new Text($"Count: {_count.Value}").FontSize(28),
            new Button("Increment", () => _count.Value++)
        ).Padding(24);
}
```

That `Button` is a `UIButton` on iOS, an `android.widget.Button` on Android and an `NSButton`
on macOS. All five platforms use Flexbox (via [Taffy](https://github.com/DioxusLabs/taffy)) for layout.

[Compare .NET MAUI alternatives](https://dotnative.dev/dotnet-maui-alternatives/) · [Mobile example](https://dotnative.dev/csharp-native-mobile-apps/) · [Desktop walkthrough](https://dotnative.dev/csharp-cross-platform-desktop/)

## Quick start

### Windows and Linux

Use the .NET 10 SDK. The published template downloads the CLI and prebuilt
Rust renderer for the default app. On Windows x64 install Visual Studio Build
Tools with **Desktop development with C++** and the Windows SDK. On Linux use
a graphical session with GTK 4.8 or newer. On a fresh Linux account, ensure
the data directory exists first with `mkdir -p "${XDG_DATA_HOME:-$HOME/.local/share}"`.

```sh
dotnet new install DotNative.Templates@0.1.0-rc.6
dotnet new dotnative -n MyApp
cd MyApp
dotnet run
```

The first run downloads the matching DotNative CLI and renderer from NuGet. Click **Increment** and **Reset** in the WinUI 3 or GTK 4
window. Edit `App.cs` to try hot reload. For repository samples and
troubleshooting, see [Getting started](docs/getting-started.md).

### iOS, macOS and Android

On an Apple Silicon Mac, install the .NET 10 SDK. For iOS and macOS, install
Xcode. The template uses prebuilt native libraries from NuGet.

```sh
dotnet new install DotNative.Templates@0.1.0-rc.6
dotnet new dotnative -n MyApp
cd MyApp
dotnet run                       # booted iOS Simulator
dotnet run -r osx-arm64          # native macOS window
```

With the CLI built from this checkout, `dotnative publish mac --project ./MyApp`
writes one ad-hoc signed AppKit executable to `MyApp/artifacts/publish/osx-arm64/MyApp`.
See [macOS publishing](tools/DotNative.Cli/README.md#publish-one-macos-executable) for limitations.

For Android, boot an ARM64 emulator and run
`dotnet run -r linux-bionic-arm64 -p:DisableUnsupportedError=true`.
This NativeAOT path is experimental. See the
[generated app instructions](templates/DotNative.App/README.md) for SDK, NDK and JDK setup.

## How it works

```
C# components ──(binary diff)──▶ Rust core (Taffy layout) ──▶ Native controls
     ▲                                                              │
     └──────────────────── events (taps, text, scroll) ─────────────┘
```

1. Components return immutable element trees. When `State<T>` changes, only the
   affected components rebuild.
2. The managed side diffs the trees and sends a compact binary command batch
   ([protocol](docs/protocol.md)) to the Rust core.
3. The core runs Flexbox layout and tells the platform adapter which native views
   to create, update, move or remove.
4. Native events come back as node IDs; C# runs the current callback.

The default iOS, macOS and Android template builds use NativeAOT. Windows and
Linux development (`dotnet run`) runs C# in a separate managed process for hot
reload; `dotnative publish windows|linux` builds a standalone one-process
application instead.
More detail in [architecture](docs/architecture.md).

## What you get

- **Native controls**: text fields with real IME/autofill, native lists, switches,
  pickers, sheets, tab bars (`UITabBar`, Material `BottomNavigationView`), sidebars.
- **Virtualized lists**: [`ListView<T>`](docs/virtual-lists.md) mounts only visible rows,
  reuses `UICollectionView`/`RecyclerView` cells and keeps the scroll anchor stable.
- **State and DI**: `State<T>`, shared DI state, scoped themes,
  [Microsoft.Extensions.DependencyInjection](docs/startup-and-di.md).
- **Navigation**: push/pop, modals, system Back, [adaptive navigation](docs/adaptive-navigation.md).
- **Plugins**: native services over channels, with typed contracts generated from C#
  interfaces. [Plugin support](docs/platform-support.md#first-party-plugin-support)
  varies by platform.
  [Write your own](docs/plugin-authoring.md) with `dotnative plugin new`.
- **Hot reload** in development through a separate managed host ([docs](docs/hot-reload.md)).
- **Optional SkiaSharp renderer** (experimental) for managed iOS and Android apps: [docs](docs/skia-renderer.md).

## Samples

| Sample | What it shows |
|---|---|
| [Counter](Samples/Counter/App.cs) | The smallest app |
| [WidgetSamples](Samples/WidgetSamples/App.cs) | Forms, themes, navigation, sidebars, bottom bars, plugins |
| [FaliNamIgrac](Samples/FaliNamIgrac/README.md) | Port of a real sports-matchmaking app: auth, chat, maps, ads, Firebase (bring your own backend config) |

## Status

The released CLI can publish a standalone application folder on Windows and Linux.
Run `dotnative publish windows` or `dotnative publish linux` from the generated
project on the target system. The default publish mode uses NativeAOT. Hot reload
uses a separate managed process. Building the renderer from source or linking
static desktop plugins needs Rust 1.94.0 and platform tools.
See [desktop requirements](docs/desktop-preview.md#publishing-a-standalone-application).

The bundled [FilePicker](plugins/DotNative.FilePicker/README.md) demonstrates a
typed plugin across five platforms. The bundled DeviceInfo example reads the iOS
major version only. Check the [support matrix](docs/platform-support.md) for each
service. Studio, MCP and the optional Skia renderer are experimental.

[Mobile release checks](docs/mobile-release.md) include a development-signed
iOS IPA and test-signed Android app bundles. On an iPhone 16 Pro, XCTest
checked startup, text entry and background/resume in FaliNamIgrac. It also
audited accessibility labels on the landing and login screens.

Android NativeAOT is experimental. Test signing, store distribution, text
input, accessibility and lifecycle behavior on your target devices.

## Development and verification

DotNative is a solo project developed with extensive use of AI coding agents.
The maintainer reviews the architecture and release decisions.

- [CI](.github/workflows/ci.yml) selects jobs by changed paths on pull requests
  and pushes to `main`. Desktop checks include AppKit smoke tests, GTK mouse
  and keyboard tests, and Windows engine tests. The
  [WinUI 3 control tests](.github/workflows/desktop.yml) run in a manual workflow.
- Mobile CI builds [Counter](Samples/Counter/App.cs) for the iOS Simulator and
  as an Android APK. Neither job runs the app. The [FaliNamIgrac](Samples/FaliNamIgrac/README.md)
  feature and application tests run separately on .NET 10.
- CI builds all five platforms. Desktop jobs exercise selected interactions.
  Mobile runtime checks are separate from CI builds.

For bug reports, include the SDK version, OS, architecture and a small reproducer.

## Documentation

- [Getting started](docs/getting-started.md) · [Architecture](docs/architecture.md) · [Startup and DI](docs/startup-and-di.md)
- [Styling](docs/styling-capabilities.md) · [Themes](docs/theming.md) · [Text input](docs/text-input.md) · [Scrolling](docs/nested-scrolling.md)
- [Plugins](docs/plugin-authoring.md) · [Platform .NET bindings](docs/platform-bindings.md) · [CLI](tools/DotNative.Cli/README.md)
- [Hot reload](docs/hot-reload.md) · [Windows and Linux desktop](docs/desktop-preview.md) · [Mobile release](docs/mobile-release.md)

## Building the framework

```sh
bash scripts/check-core.sh   # formatting checks, C# and Rust tests, template parity
```

Needs the .NET SDK pinned in `global.json` (10.0.405+) and Rust (pinned by
`rust-toolchain.toml`, installed by rustup on first use).

On an Apple Silicon Mac with Xcode, run these from the repository root.
Boot an iOS Simulator before running WidgetSamples.

```sh
dotnet run --project tools/DotNative.Cli -- run mac --hot-reload --project Samples/Counter
dotnet run --project Samples/WidgetSamples/WidgetSamples.csproj
```

`src/` C# API · `native/core/` Rust engine and platform adapters · `plugins/`
first-party plugins · `tools/` CLI · `templates/` app template.
See [CI runs](https://github.com/kantagara/DotNative/actions/workflows/ci.yml)
and [release instructions](docs/release.md).

## Contributing

Bug reports are welcome: include the commit or package version, OS and architecture,
the exact command, SDK versions and a minimal reproduction. See [CONTRIBUTING.md](CONTRIBUTING.md).

[MIT license](LICENSE). Third-party dependencies keep their own licenses.
