# DotNative

**Write your UI in C#. Get real native controls on iOS, Android and macOS.**
No web view, no custom-drawn widgets, no JIT on device. Just NativeAOT C# driving UIKit,
Android Views and AppKit through a small Rust layout core.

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
on macOS. Layout is Flexbox (via [Taffy](https://github.com/DioxusLabs/taffy)) and
identical everywhere.

> **Status: early preview (`0.1.0-beta`).** The API can still change. iOS, Android and
> macOS are the supported targets. Windows (WinUI 3) and Linux (GTK 4) run in a
> development host only. See [what is missing for 1.0](#status).

## Quick start

Requires the .NET 10 SDK and Xcode (iOS/macOS) or the Android SDK 36 + NDK (Android).
No MAUI workload and no Rust toolchain are needed for apps.

```sh
dotnet new install DotNative.Templates::0.1.0-beta.3
dotnet new dotnative -n MyApp
cd MyApp
dotnet run                      # booted iOS Simulator
dotnet run -r osx-arm64         # native macOS window
```

Android, device builds and signing: see the [generated app README](templates/DotNative.App/README.md)
and the [getting-started guide](docs/getting-started.md).

## How it works

```
C# components ──(binary diff)──▶ Rust core (Taffy layout) ──▶ UIKit / Android Views / AppKit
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

Everything is compiled ahead of time: the app is one NativeAOT binary plus a static
Rust library. More detail in [architecture](docs/architecture.md).

## What you get

- **Native controls**: text fields with real IME/autofill, native lists, switches,
  pickers, sheets, tab bars (`UITabBar`, Material `BottomNavigationView`), sidebars.
- **Virtualized lists**: [`ListView<T>`](docs/virtual-lists.md) mounts only visible rows,
  reuses `UICollectionView`/`RecyclerView` cells and keeps the scroll anchor stable.
- **State and DI**: `State<T>`, shared DI state, scoped themes,
  [Microsoft.Extensions.DependencyInjection](docs/startup-and-di.md).
- **Navigation**: push/pop, modals, system Back, [adaptive navigation](docs/adaptive-navigation.md).
- **Plugins**: native services over typed channels (secure storage, preferences,
  share, image picker, maps, Firebase, Google Mobile Ads, Cognito, …).
  [Write your own](docs/plugin-authoring.md) with `dotnative plugin new`.
- **Hot reload** in development through a separate managed host ([docs](docs/hot-reload.md)).
- **Optional Skia renderer** (experimental) for pixel-identical UI: [docs](docs/skia-renderer.md).

## Samples

| Sample | What it shows |
|---|---|
| [Counter](Samples/Counter/App.cs) | The smallest app |
| [WidgetSamples](Samples/WidgetSamples/App.cs) | Forms, themes, navigation, sidebars, bottom bars, plugins |
| [FaliNamIgrac](Samples/FaliNamIgrac/README.md) | Port of a real sports-matchmaking app: auth, chat, maps, ads, Firebase (bring your own backend config) |

## How it compares

| | DotNative | .NET MAUI | Avalonia | Uno Platform |
|---|---|---|---|---|
| Controls | Platform native | Platform native (handlers) | Own, drawn with Skia | Own (WinUI API), native or Skia |
| Layout | Flexbox (Taffy, Rust) | MAUI layouts | Avalonia layouts | WinUI layouts |
| UI language | C# only | XAML or C# | XAML or C# | XAML or C# |
| Runtime on device | NativeAOT only | .NET for iOS/Android (Mono AOT by default) | .NET for iOS/Android | .NET for iOS/Android |
| Maturity | Early preview | Stable | Stable | Stable |

We are rebuilding the same slice of FaliNamIgrac in all four frameworks to compare
code size, plugin availability, app size, startup, memory, scrolling and build time.
Spec and results: [`comparisons/fni-slice`](comparisons/fni-slice/SPEC.md).

## Status

**Works today (preview):** iOS, Android and macOS apps from the template, NuGet
packages with provenance attestations, virtualized lists, navigation, text input,
first-party plugins. CI builds iOS and Android on every change.

**Not done yet (needed for 1.0):**
- Physical-device testing and store submission (so far: simulators and emulators).
- Android NativeAOT path is still marked experimental.
- Production host for Windows and Linux ([design](docs/desktop-production-host.md)).
- Device performance baselines, an accessibility pass, a frozen public API.

Full list: [production milestones](docs/production-roadmap.md) and the
[platform support matrix](docs/platform-support.md).

## Documentation

- [Getting started](docs/getting-started.md) · [Architecture](docs/architecture.md) · [Startup and DI](docs/startup-and-di.md)
- [Styling](docs/styling-capabilities.md) · [Themes](docs/theming.md) · [Text input](docs/text-input.md) · [Scrolling](docs/nested-scrolling.md)
- [Plugins](docs/plugin-authoring.md) · [Platform .NET bindings](docs/platform-bindings.md) · [CLI](tools/DotNative.Cli/README.md)
- [Hot reload](docs/hot-reload.md) · [Desktop preview](docs/desktop-preview.md) · [Mobile release](docs/mobile-release.md)

## Building the framework

```sh
bash scripts/check-core.sh   # format, C# and Rust tests, template parity
```

Needs the .NET SDK pinned in `global.json` (10.0.405+) and Rust (pinned by
`rust-toolchain.toml`, installed by rustup on first use). Run the samples from source with:

```sh
dotnet run --project tools/DotNative.Cli -- run mac --hot-reload --project Samples/Counter
dotnet run --project tools/DotNative.Cli -- run ios --bindings --project Samples/WidgetSamples
```

`src/` C# API · `native/core/` Rust engine and platform adapters · `plugins/`
first-party plugins · `tools/` CLI · `templates/` app template.
[CI](https://github.com/kantagara/DotNative/actions/workflows/ci.yml) runs on every push
and pull request; releases are described in [docs/release.md](docs/release.md).

## Contributing

Bug reports are welcome: include the commit or package version, OS and architecture,
the exact command, SDK versions and a minimal reproduction. See [CONTRIBUTING.md](CONTRIBUTING.md).

[MIT license](LICENSE). Third-party dependencies keep their own licenses.
