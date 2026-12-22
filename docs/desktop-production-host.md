# Windows/Linux standalone host

The default output is a standalone application folder. Windows also offers a self-extracting launcher and Linux supports AppImage. Signing and distribution are handled separately.

For commands and requirements aimed at app authors, see
[Publishing a standalone application](desktop-preview.md#publishing-a-standalone-application).

## Process model

One process. The managed executable (NativeAOT by default, CoreCLR with
`--runtime managed`) owns `main`. The Rust core is a shared library beside it:
`core.dll` on Windows, `libcore.so` on Linux, built with cargo features
`desktop,managed-host`.

At startup the executable:

1. Loads the core library from **its own directory only**. It never searches
   `PATH` or the working directory.
2. Registers the managed callback table with `dotnative_register_managed_host`.
3. Passes the window title with `dotnative_desktop_configure`.
4. Calls `dotnative_runner_main`, which runs the existing Win32/WinUI or GTK main
   loop on the calling (main) thread.

The loop calls managed code through the callback table. There is no TCP socket,
no preview token, no second process and no `DotNative.DevHost`. Development is
unchanged: `dotnet run` and `dotnative run windows|linux --hot-reload` still use
the two-process preview (native renderer plus managed DevHost over authenticated
loopback). `dotnative run windows|linux --bindings` now builds and launches the
same in-process application that `publish` produces.

## Window activity

Both the Windows and Linux preview and standalone hosts expose the main
window's activity through `IApplicationLifecycle`. Read it during a build for
reactive UI, or check it before refreshing a foreground-only view.

```csharp
using DotNative;
using Microsoft.Extensions.DependencyInjection;

// Inside a refresh method with access to the application's IServiceProvider.
var lifecycle = services.GetRequiredService<IApplicationLifecycle>();
if (lifecycle.Activity != ApplicationActivity.Active)
    return;
await RefreshInboxAsync();
```

The session starts `Inactive`. Once the window appears, activation reports
`Active` and switching to another window reports `Inactive`. Hiding the main
window or minimizing it reports `Background` when the OS exposes that state.
Restoring it reports the observed activation state. Closing the session
transitions to `Stopping`. Keep initial rendering independent of activation
because Windows shows the window after its first committed layout.

The UI pump samples the top-level window before dispatching work. Repeated
states are suppressed, and a focus change entirely between two samples may
be missed. On Wayland a compositor may withhold minimized state, so a hidden
window can appear inactive. Treat these signals as hints for scheduling.
Save important edits when they happen, since forced termination can bypass
shutdown.

## Lifecycle and threading

- The main thread owns the native loop. Managed callbacks (`start`, `resize`,
  `tick`, `pump`, `stop`, `activity`, theme, accessibility, insets) run on that thread, so
  managed UI work and native UI calls share one thread, as on Apple platforms.
- Managed ticks happen inside the loop. A frame tick advances animation; the
  `pump` callback (below) drains work without advancing a frame.
- Closing the window disposes the application (`stop`), the loop returns and the
  process exits with code 0.
- Unhandled startup errors and managed errors are written to a log file:
  Windows `%LOCALAPPDATA%\DotNative\Logs\`, Linux
  `$XDG_STATE_HOME/dotnative/logs/` (default `~/.local/state/dotnative/logs/`).

Custom hosts using `ApplicationSession.Start` may dispose synchronously on
the UI thread after initialization. Both disposal paths signal Stopping once,
cancel cooperative background work and detach the renderer. A throwing
lifecycle subscriber does not skip cleanup. During startup or with services
requiring asynchronous disposal, await `DisposeAsync()` and keep pumping the
dispatcher until it completes.

## ABI additions

Declared in `native/core/include/dotnative_core.h`; the runner is in
`native/core/src/platform/desktop/runner.rs`.

| Symbol | Purpose |
| --- | --- |
| `dotnative_register_managed_host(version, size, callbacks)` | Callback table version 3 adds `int32_t (*pump)(void)`: process dispatcher work, plugin replies and native events without advancing the animation frame. Desktop input wake-ups between vsync frames use it. A version 2 table (without `pump`, with its smaller size) is still accepted. |
| `dotnative_desktop_configure(title, title_len, width, height)` | Optional, before `dotnative_runner_main`. `title` is UTF-8 bytes (null with length 0 keeps the default); `width` and `height` are the initial client size in device-independent pixels (0 keeps the default). Returns 0, or -1 for invalid arguments. |
| `dotnative_runner_main(argc, argv)` | Runs the desktop loop on the calling thread until the window closes; returns the process exit code. |

## Shared library

The host loads the Rust core as a shared library.

- It avoids MSVC C-runtime and duplicate-symbol conflicts between the Rust
  staticlib and the NativeAOT runtime on Windows.
- It needs no GTK link-line discovery in MSBuild on Linux.
- Native plugins are linked into the core exactly as the preview already does.
- The same core binary works with `--runtime managed`.

The cost is one more file to ship and a load step at startup. Managed bootstrap
resolves the library from the executable's directory.

## Windows specifics

- The WinUI renderer remains a separate NativeAOT library
  (`DotNative.WinUI.dll`). A published Windows app therefore contains **two
  NativeAOT runtimes in one process**: the application and the renderer. That
  costs size and memory and is a known item to revisit.
- The Windows App SDK is bundled self-contained, the core links the static C
  runtime and plugins are compiled `/MT`. The target machine needs no .NET, no
  Windows App SDK runtime install and no Visual C++ redistributable. Windows 10
  1809 or later.
- The application is unpackaged. The icon is taken from `Platform/Windows/app.ico`
  if present.

## Linux specifics

- The target machine needs GTK 4.8 or later, `libicu` unless the app sets
  `InvariantGlobalization=true`, and a glibc at least as new as the build
  machine's.
- There is no `.desktop` file or icon generation.

## Plugins

Native (C/C++) plugin sources are compiled and linked into `core.dll` /
`libcore.so`. Managed (C#) plugins are compiled into the executable. Both are
called in-process through the same typed contracts and C ABI as on mobile, not
through the development transport.

Verified with the in-tree fixtures (`tests/native/plugins/NativeProbe` in C++ and
`ManagedProbe` in C#), with `DotNative.BindingsProbe` in Counter, and with
`DotNative.FilePicker` linked into WidgetSamples. The separately published
plugins (Preferences, SecureStorage, Share, Toast, MapLauncher, PdfView) live in
their own repositories and were **not** individually verified against published
desktop apps.

## Build flow

`dotnative publish windows|linux --project <dir or csproj>`
(`tools/DotNative.Cli/DesktopPublish.cs`):

1. The released CLI restores the matching prebuilt renderer from NuGet. Source builds and static native plugins use Rust 1.94.0 to build the core with `desktop,managed-host` enabled.

2. On Windows, publishes `DotNative.WinUI.dll` and the self-contained Windows App
   SDK files.
3. Publishes the application executable (NativeAOT, or CoreCLR with
   `--runtime managed`).
4. Assembles the output folder, archive and symbols.

Options: `--project`, `--arch x64|arm64` (default: the build machine's),
`--output` (default `<app>/artifacts/publish/<rid>`), `--runtime nativeaot|managed`.

Build on the target OS using the .NET 10 SDK. Windows needs Visual Studio
Build Tools with **Desktop development with C++** and a Windows SDK. Linux
needs GTK 4.8 or newer, plus Clang and zlib development files for NativeAOT.
Linux source builds also need pkg-config and the GTK development headers.

## Output layout

```text
<output>/
  <App>/                      the folder to ship
    <App>.exe, core.dll, DotNative.WinUI.dll, Windows App SDK files   (Windows)
    <App>, libcore.so                                                 (Linux)
  <App>-win-arm64.zip         (Windows) / <App>-linux-x64.tar.gz (Linux) style archive
  symbols/                    PDBs, .dbg or unstripped core; not shipped
```

## Verification

Scripted smoke tests start the published executable alone:

- `tests/native/windows-standalone-smoke.ps1` (UI Automation).
- `tests/native/linux-standalone-smoke.py` with
  `tests/native/run-linux-standalone.sh` (AT-SPI and X11 input under Xvfb).

They click **Increment** three times and **Reset** in Counter and check the
labels, add an item to the cart in WidgetSamples, check that the plugin fixture
prints `PLUGIN_RESULT PASS`, assert a single process with no listening TCP
socket, close the window and require exit code 0.

These passed on Windows 11 ARM64 (Parallels VM) and on Ubuntu 24.04 arm64
(container, Xvfb). The CI job `desktop-publish` (`scripts/ci/jobs/desktop-publish.sh`)
runs the same checks on `windows-latest` x64 and `ubuntu-24.04` x64 for pull
requests, with arm64 runners as non-blocking entries. Results apply to the exact
commit that ran; the Linux runs used X11, not Wayland.

## Session lifetime regression check

Run `dotnet run --project tests/DotNative.Tests -c Release -- --session-stress`
to open and retire 1,024 managed application sessions in one process. Each
session renders, receives Active and Background, and shuts down. The test
alternates synchronous and asynchronous disposal, keeps the dispatcher and
localization service alive, drains callbacks and forces collection. It fails
if any session or host remains reachable or any work is queued. It uses a
sink transport, so native window and GPU lifetimes need separate tests.
