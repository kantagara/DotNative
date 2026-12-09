# Optional SkiaSharp renderer

Status: **experimental mobile GPU and desktop integration**, developed in the private repository.
Native remains the default. `DotNative.Skia` is a separate, non-packable project;
applications that do not reference it do not acquire SkiaSharp or HarfBuzz.

The target is the same DotNative application on either renderer. The current
integration runs the **existing FaliNamIgrac `AppRoutes` and `RouteHost`**, including
authentication screens, route transitions and authenticated home, with original
fonts, images, notifiers and styling. There are no separate Skia screen implementations.
This is not yet production support for the entire FaliNamIgrac application.

## Run the actual sample comparison

On macOS, with .NET 10, Rust and Xcode command-line tools installed, first restore
the sample's pinned plugin sources as described in its README, then:

```sh
bash Samples/FaliNamIgrac/compare-renderers.sh
```

The window shows native AppKit controls on the left and the managed Skia painter
on the right. Both use the same mobile application composition with the iOS presentation
profile; this is a desktop layout comparison, **not an iOS device validation**.
Each side has independent form state. Resize the window, enter a synthetic email
and password, use Tab, reveal the password, and compare the results.

The script builds a local development bundle at
`artifacts/renderer-compare/FaliNamIgrac-Renderers.app`. It is not a signed release.
To capture both views and close automatically:

```sh
bash Samples/FaliNamIgrac/compare-renderers.sh --seconds 4 --capture artifacts/fni-comparison
```

This host deliberately uses the shared test service fixtures: it does not load
`.env`, contact the real authentication backend, or initialize mobile plugins.
The comparison starts at login and uses the real route graph. Authentication is
a local fixture; social sign-in and mobile plugin journeys are not connected.
The fixture home has no catalog search service. Use synthetic values. Native
AppKit and Skia font metrics can differ; pixel equality is not claimed.

## Implemented

- Existing component/state/reconciliation runtime and DNTV commands.
- Existing Rust `Engine` and Taffy layout, in an independent session.
- Containers, `Text`, `Button`, `Image`, single- and multiline `TextField`, and `ScrollView`.
- HarfBuzz shaping, embedded TTF/OTF fonts, family/weight/italic selection,
  grapheme-safe wrapping, explicit lines, line height, line limits, left/center/right
  alignment and trailing ellipsis. Measurement and painting use the same code.
- Decoded image/font resource cache with content keys, session ownership and a
  bounded budget. Image contain/cover/fill/none/scale-down and alpha-mask tinting.
- Rounded backgrounds/clips, per-corner radii, per-side solid/dashed/dotted borders,
  translation/scale/rotation and planar projective transforms, paint order and group opacity via an offscreen layer.
- Linear/radial/conic gradients, rounded background images and outer shadows.
- Rich text spans with per-span color/font size/weight/italic/family, wrapping and
  shared baselines; underline/strikethrough. Rich-text ellipsis remains unsupported
  and is rejected explicitly.
- Transform-aware input against the same committed geometry and ancestor clips.
  Overlaid buttons take precedence over text fields; disabled controls block input.
- Scroll offset persistence, viewport/content clamping, `ScrollController` jumps,
  and layout/scroll events sent after the render transaction.
- Field focus, typed input, submission, password masking/reveal, selection and caret
  drawing, horizontal caret scrolling and an IME composition/commit boundary.
- Multiline field wrapping, per-line selection, CRLF handling, vertical caret
  scrolling and two-dimensional pointer-to-text mapping. Current caret layout is LTR.
- `SkiaHostTransport` composes the renderer with an existing `IPluginTransport`.
  The platform host owns plugin initialization, reply polling and teardown; this
  adapter does not implement embedded native plugin views.
- A macOS comparison host using `NSTextInputClient` for keyboard/marked text,
  clipboard commands and basic keyboard selection; the visible field stays Skia.
- ABI version/structure-size checks before native callbacks; callbacks copy borrowed
  data and keep exceptions inside the managed boundary.

The AppKit backend also accepts single-line input options for this comparison,
uses a real secure editor for passwords, preserves node identity and restores
focus when reveal changes the native editor class, styles placeholders and emits
submit events. Mobile keyboard/autofill hints do not
establish desktop or mobile autofill support.

## Architecture and reuse

| Responsibility | Owner / pattern |
| --- | --- |
| Components, state, reconciliation, lifecycle | Existing DotNative runtime |
| Renderer destination | Existing `ICommandTransport` strategy |
| Protocol validation and layout | Existing Rust `Engine` and Taffy |
| Borrowed ABI and presentation payloads | `SkiaLayoutSession` adapter |
| Committed hierarchy, transforms and input geometry | Immutable `SkiaScene` snapshot |
| Fonts, shaping, wrapping and text measurement | Shared `SkiaTextRenderer` |
| Caret, selection and point-to-text coordinates | Shared `SkiaInputLayout` |
| Resource ownership and decode limits | `SkiaResources` |
| Painting | Shared `SkiaPainter` and `SkiaBoxPainter` |
| Public renderer/input API and lifetime | `SkiaRenderer` facade |
| AppKit surfaces, device scale, OS input and event loop | Comparison host adapter |

Platform hosts must not duplicate controls, layout or painting. The AppKit host
only supplies a surface and OS events; both renderers execute the original sample
component. The comparison and managed tests share their service fixtures.

A host draws in logical coordinates, scales its canvas by the device scale, drains
the application dispatcher, then calls `DispatchPendingEvents(host)` outside
`Flush`. `Revision` changes on a committed scene, input editing or scroll change
and can be used to avoid painting unchanged frames. An OS editor provides
`UpdateEditing` for marked/selected text and `CommitText` for committed text.
Unsupported operations fail explicitly; a failed flush faults the renderer.
Dispose the renderer on its owning UI thread after disposing its application host.

## Verification

```sh
cargo build --locked --manifest-path native/skia-layout/Cargo.toml
DOTNET_ROLL_FORWARD=Major dotnet run --project tests/DotNative.Skia.Tests -- artifacts/skia-expanded
dotnet run --project tests/FaliNamIgrac.Renderer.Tests
```

The first executable checks state changes, drawing, transformed hit testing,
clipping, overlap, disabled controls, group opacity, image tint/aspect fit, scroll
controllers, input/composition separation, disposal and invalid commands. The
second renders the actual login with its assets and verifies email/password
updates, reveal, animation state, busy state and scrolling, then traverses landing,
registration, recovery, login, authenticated home and sign-out through `AppRoutes`.
Pixel regressions cover all three gradient kinds, shadow offsets, rounded background
images and colored rich text wrapping. The application checks write PNGs under
`artifacts/fni-renderer`.

The framework's 44 managed tests and 63 Rust tests passed (one existing Rust
performance test remains ignored), as did the existing FaliNamIgrac suite, the new
renderer suites, targeted CSharpier checks and Skia Clippy. The repository-wide
format check stops on pre-existing formatting in `ApplicationSession.cs` and
`DispatcherSynchronizationContext.cs`; those unrelated files were not reformatted.

Interactive desktop verification covered email input, Tab focus, password masking,
reveal and form-button enablement on both renderers. Basic marked-text support exists, but a full
matrix of real input methods has not been validated.

## Mobile GPU hosts

`dotnative run ios|android --bindings --renderer skia --runtime managed` now builds
and runs a whole-application Skia host. iOS uses Metal through `MTKView`; Android
uses an EGL/OpenGL ES `TextureView`. Both use the shared scene, Taffy layout,
painter, input model and `SkiaHostTransport`. Platform adapters own only the GPU
surface, OS text editor and accessibility bridge. Existing native runners continue
to supply lifecycle, safe areas, preferences and plugin channels.

Text input uses a UIKit text view / Android edit text for the system keyboard and
composition, while Skia paints the field. Keyboard type, return action, multiline,
password and capitalization are forwarded. Composing text remains separate from
committed application state. Basic touch scrolling and background/resume work.
The accessibility bridge exposes visible text, buttons, labelled images, scroll containers and fields, clipped bounds,
disabled state, activation and screen-reader page scrolling; password values are never exported.
Use `AccessibilityLabel` on a node to name icon/composite controls explicitly. Labels
come from the committed `RenderHost` tree; metadata-only updates invalidate the OS
accessibility bridge independently of visual drawing. Native OS presenter parity
for these explicit labels is not yet implemented.

Release commands and signing profiles are documented in [mobile-release.md](mobile-release.md).

### Verification (2026-10-29)

- iOS simulator XCTest: GPU host, accessibility lookup/activation, reactive click,
  email submission without losing the last character, multiline editing and resume.
- Android emulator: the same input/lifecycle checks, password redaction and scrolling.
- Full FaliNamIgrac builds and reaches its language picker on both platforms with
  the real plugin startup. Firebase, preferences and session initialization run.
  Backend sign-in, purchases/ads and authenticated journeys are not covered.
- Headless tests cover scene/input behavior and accessibility redaction, hidden
  controls and disabled activation. Renderer-selection tests cover project imports,
  command-line overrides and template defaults.

Fixture sources and repeatable checks are in `tests/native/skia-mobile/`.
Stage with `python3 tests/native/skia-mobile/stage.py artifacts/skia-mobile-app`,
then build that project with the mobile CLI. The iOS XCTest source can be staged
with `tests/native/ios-interactions/generate-project.rb`; the Android check is
`python3 tests/native/skia-mobile/android-smoke.py` after installing the fixture APK.

Initial simulator verification used .NET iOS 26.5 with Xcode 27.1 and an explicit
`ValidateXcodeVersion=false` override. Subsequent physical-device verification
uses matching .NET SDK 10.0.402 / iOS workload 27.1.10018 and Xcode 27.1, with
version validation enabled. FaliNamIgrac passed startup, landing/login description
audits, email entry and background/resume on an iPhone 16 Pro (iOS 27). A
development-signed IPA and test-signed Android AAB were generated; the latter
passed signature and 16 KB alignment checks for all 15 native libraries.
Production distribution identities are deferred; see [mobile-release.md](mobile-release.md).

## Remaining production gates

Mobile Skia is runnable, but remains experimental until these gates are met:

- Physical-device GPU/performance, memory, rotation and prolonged lifecycle testing;
  production signing and store validation. Physical Android testing remains pending.
- Real VoiceOver/TalkBack gesture navigation and broader composite/icon label coverage,
  full keyboard navigation, selection gestures, bidi caret behavior and undo/redo.
- Font fallback, mixed-direction paragraphs, variable fonts and richer typography.
- Inertial scrolling, nested gesture arbitration and broader virtualized-list coverage.
- Embedded native plugin views, remaining controls and complete 3D composition.
- Authenticated FaliNamIgrac/backend/plugin journeys and cache/performance tuning.
- Skia desktop application hosts, cross-process hot reload and NativeAOT hosting.
  The existing macOS comparison still uploads a CPU raster frame.

API references: [SkiaSharp packages](https://github.com/mono/SkiaSharp/blob/main/documentation/dev/packages.md),
[HarfBuzz shaping](https://github.com/mono/SkiaSharp/blob/main/source/SkiaSharp.HarfBuzz/SkiaSharp.HarfBuzz/SKShaper.cs).

## Selecting a renderer

Use `dotnative renderers` to compare the two options and see their current availability.
The project property is `<DotNativeRenderer>native</DotNativeRenderer>`; an explicit
`--renderer native|skia` overrides the evaluated MSBuild property (including imports
and conditions). Runtime selection remains independent: `--runtime managed|nativeaot`.

The template exposes `dotnet new dotnative -n MyApp --renderer native|skia`, defaulting
to native. Skia selects the managed runtime. For an existing project, set:

```xml
<DotNativeRenderer>skia</DotNativeRenderer>
<DotNativeRuntime>managed</DotNativeRuntime>
```

Or override the project for one run:

```sh
dotnative run android --bindings --project Samples/FaliNamIgrac --renderer skia --runtime managed
dotnative run ios --bindings --project Samples/FaliNamIgrac --renderer skia --runtime managed --device <simulator-UDID>
```

Use `--renderer native` to compare the same screens with platform controls. Skia
currently requires the CLI managed mobile host; direct package builds, NativeAOT,
desktop hosts and preview/hot reload fail with an actionable diagnostic.

Host composition reuses the existing startup (`main` is adapted to `Func<Task>`):

```csharp
var renderer = new SkiaRenderer(new PresentationTarget(NativePlatform.Android));
var transport = new SkiaHostTransport(renderer, platformPluginTransport);
var session = ApplicationSession.Begin(main, dispatcher, transport, width, height);
```

The host forwards viewport, insets, activity, system theme and accessibility preferences
through `ApplicationSession`; it draws the renderer on its Skia surface and sends plugin
replies to `session.Channels`. Dispose the session before the renderer and plugin host.
Mobile adapter sources live in `eng/skia/` and are included only for Skia builds.

## Bidirectional text and RTL

The Skia renderer follows the engine's resolved layout direction (application base
direction, `FlowDirection` on a subtree). Taffy mirrors rows, start/end alignment and
logical edges; the renderer receives each node's direction and draws accordingly:

- `TextAlignment.Start`/`End` resolve to the physical right/left edge in RTL subtrees.
  `Left`/`Right`/`Center` stay physical. Justify is still rejected.
- Each line is split into visual-order level runs with the Unicode Bidirectional
  Algorithm (UAX #9, `unicode-bidi` crate, MIT/Apache-2.0, exported as
  `dotnative_skia_bidi_runs`). Every run is shaped by HarfBuzz with an explicit
  direction and drawn left to right, so mixed Arabic/Hebrew, Latin, European and
  Arabic-Indic digits order correctly. RTL nodes use an RTL paragraph base.
- Lines that contain no right-to-left characters in an LTR node keep the original single
  shaping call, so LTR output is pixel-identical to earlier versions.
- Images opted into `MirrorInRtl` are flipped horizontally around their centre when the
  resolved direction is RTL.

Limitations: rich text reorders inside each span and places spans right-to-left in RTL
paragraphs, but does not run BiDi across span boundaries. Line wrapping measures logical
text (correct widths, not bidi-aware break preference). Text input editing, caret and
selection geometry remain logical/LTR; RTL input displays and edits but the caret follows
logical order.
