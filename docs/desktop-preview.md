# Windows and Linux desktop

Windows uses WinUI 3 and Linux uses GTK 4. Both use Taffy for layout.

There are two ways to run an app:

- **Development (hot reload):** `dotnet run` or `dotnative run <platform> --hot-reload`
  starts the native renderer and runs C# in DotNative.DevHost under `dotnet watch`, a
  second process. This is the development feature; see [below](#development-hot-reload).
  `run <platform> --bindings` builds and launches the same in-process application that
  `publish` produces; see [first-run instructions](getting-started.md).
- **Publishing:** `dotnative publish windows|linux` builds a standalone one-process
  application folder ([below](#publishing-a-standalone-application)). Use `--single-file` on Windows for a self-extracting launcher or `--appimage`
  on Linux for an AppImage. Without a platform argument the CLI targets the current OS.

## Development (hot reload)

For a generated project, follow [the template quick start](getting-started.md#create-an-app-on-windows-or-linux) and run `dotnet run` from the app directory. The commands below use the repository CLI from the checkout root. On Windows use an x64 Visual Studio developer shell.

The published rc.5 template uses prebuilt renderers for the default app. No Rust installation is needed for that path.

For the repository commands below, install the .NET 10 SDK and Rust 1.94.0. Windows requires the MSVC Rust toolchain,
Visual Studio C++ Build Tools and Windows SDK. Linux requires GTK 4.8+ and
`pkg-config` (on Debian/Ubuntu: `build-essential pkg-config libgtk-4-dev`).

```sh
dotnet run --project tools/DotNative.Cli -- devices
dotnet run --project tools/DotNative.Cli -- run windows --hot-reload --project Samples/WidgetSamples
# Run on Linux:
dotnet run --project tools/DotNative.Cli -- run linux --hot-reload --project Samples/WidgetSamples
```

Run on the target OS. The CLI discovers its architecture, builds the native runner
in Release, starts the managed development host and launches the window. Closing
it or pressing Ctrl+C stops owned processes. The repository-root default remains
Counter; use `--project` for WidgetSamples. The CLI starts the host on an
ephemeral loopback port and passes it to the renderer. Both processes get a
fresh 256-bit token through their environment (`DOTNATIVE_PREVIEW_TOKEN`) and
prove knowledge of it with HMAC-SHA-256 before any UI or plugin traffic flows. A
process that binds the port first cannot drive the window. Standalone scripts may
still pin `DOTNATIVE_PREVIEW_PORT` (defaults: Windows 4974, Linux 4975). Without
a token both sides fall back to the legacy unauthenticated handshake and print a
warning. The bundled Windows runner starts its adjacent `managed/` host with its
own token and port. The runner writes diagnostics to
`%LOCALAPPDATA%\DotNative\Logs\dotnative-desktop.log` and `OutputDebugString`
on Windows, and to `$XDG_STATE_HOME/dotnative/logs/dotnative-desktop.log` on
Linux. Published applications run in one process with an in-process host; see
[desktop-production-host.md](desktop-production-host.md).
A managed host restart requires restarting the native renderer. Supported hot reload
edits preserve the existing session. Direct native imports in the remote managed
host do not execute in the renderer process.

## Publishing a standalone application

On Windows, generated projects recognize both `win-x64` and `win-arm64`.
Use the matching Visual Studio developer shell. If an older template produces
a DLL without an executable on ARM64, add `win-arm64` alongside `win-x64` in
the Windows `_DesktopHost` condition or regenerate the project with RC6.

The installed Linux CLI creates its SDK cache under `$XDG_DATA_HOME/DotNative/sdk`
or `~/.local/share/DotNative/sdk` on first publish. A clean account can start
with an empty data directory. Use a writable absolute path for `XDG_DATA_HOME`.

`dotnative publish windows` and `dotnative publish linux` build an application that
runs in a single process, with no development host, TCP socket or preview token.
The NativeAOT executable owns `main`; the Rust core is a shared library beside it
(`core.dll` / `libcore.so`) and runs the WinUI or GTK loop on the main thread.
Design: [desktop-production-host.md](desktop-production-host.md).

```sh
dotnative publish windows --project Samples/Counter
dotnative publish linux --project Samples/Counter --arch arm64 --output ./dist
```

Options: `--project <dir or csproj>`, `--arch x64|arm64` (default: the build
machine's), `--output <dir>` (default `<app>/artifacts/publish/<rid>`) and
`--runtime nativeaot|managed` (default NativeAOT). A generated project can run
the installed CLI with
`dotnet tool exec DotNative.Cli@<version> -- publish windows --project .`.

To distribute a single file, run the command for your OS inside the app project.

```sh
# Windows
dotnative publish windows --single-file
# Linux
dotnative publish linux --appimage
```

Both options keep the runnable folder and replace the default archive.
The Windows EXE extracts the app into the user's cache and waits for the
WinUI child process. Linux packaging requires `appimagetool` on PATH.
The target Linux desktop still needs GTK 4.8 or newer.

**Build requirements.** Build on the target OS; there are no cross-OS builds.
Cross-architecture builds are limited to what the toolchains on that OS support
(x64 and arm64 were each built on a machine of that architecture). You need the
.NET 10 SDK. Windows needs Visual Studio C++ Build Tools and a Windows SDK.
On Linux use GTK 4.8+ and install Clang and zlib development files for NativeAOT.
Release builds of the CLI restore a target-specific Rust renderer from NuGet.
Building from a checkout or linking static desktop
plugins also requires Rust 1.94.0 and the platform development tools.

**Output.**

```text
<output>/<App>/            the folder to ship
<output>/<App>-win-arm64.zip  or  <App>-linux-x64.tar.gz
<output>/symbols/          PDBs, .dbg or unstripped core; not shipped
```

Windows: `<App>.exe`, `core.dll`, `DotNative.WinUI.dll` and the self-contained
Windows App SDK files. Linux: `<App>` and `libcore.so`. A published Counter
folder for win-arm64 measured about 117 MB, almost all Windows App SDK files
(`Counter.exe` 5.1 MB, `core.dll` 0.9 MB, `DotNative.WinUI.dll` 7 MB). On
linux-arm64 the executable is 3.4 MB plus a 1.4 MB stripped `libcore.so`; the
`.tar.gz` is 2.3 MB.

**Target machine.** Windows 10 1809 or later; no .NET, Windows App SDK runtime or
Visual C++ redistributable is needed. Linux needs GTK 4.8 or later, `libicu`
unless the app sets `InvariantGlobalization=true`, and a glibc at least as new as
the build machine's.

**Limits.**

- The default output is a folder and archive. Windows `--single-file` extracts
  the app into the .NET user cache and waits on the app process. Linux `--appimage`
  requires appimagetool on PATH and GTK 4.8+ on the destination. Neither signs the result.
- A Windows app contains two NativeAOT runtimes in one process (the application
  and the WinUI renderer). This costs size and memory.
- The app icon is taken from `Platform/Windows/app.ico` if present. AppImages use a generic SVG icon.
- Native (C/C++) plugins are compiled into the core and managed (C#) plugins into
  the executable, both called in-process. Verified with the in-tree fixtures,
  `DotNative.BindingsProbe` in Counter and `DotNative.FilePicker` in
  WidgetSamples. The separately published plugins (Preferences, SecureStorage,
  Share, Toast, MapLauncher, PdfView) were not individually verified against
  published desktop apps.
- CI uses X11. See the [Hyprland checks](https://github.com/kantagara/DotNative/blob/main/tests/native/linux-wayland.md). Multiple windows and
  the Skia renderer are not available. Accessibility and control limits below
  apply.
- Closing the window disposes the app and exits with code 0. Startup and managed
  errors are logged to `%LOCALAPPDATA%\DotNative\Logs\` (Windows) or
  `$XDG_STATE_HOME/dotnative/logs/` (default `~/.local/state/dotnative/logs/`).

Verification: `tests/native/windows-standalone-smoke.ps1` (UI Automation) and
`tests/native/linux-standalone-smoke.py` with `run-linux-standalone.sh` (AT-SPI
and X11 input under Xvfb) start the published executable alone, click Increment
three times and Reset in Counter, add an item to the cart in WidgetSamples, check
the plugin fixture result, assert one process with no listening TCP socket, close
the window and require exit code 0. They passed on Windows 11 ARM64 (Parallels VM)
and Ubuntu 24.04 arm64 (container, Xvfb). The CI job `desktop-publish` runs the
same checks on Windows x64 and Ubuntu x64 for pull requests, with arm64 runners as
non-blocking entries.

## Coverage

- Stacks, native text/buttons, text input and focus, switches, radio buttons,
  sliders, images, icons and scroll containers.
- Taffy layout, DPI conversion on Windows, native hierarchy and rounded clipping.
- Native headers with actions and Back, using the shared C# Navigator and DI scopes.
- Windows controls, typography, focus, accessibility providers and scrolling are
  WinUI 3. The native shell hosts one XAML island for the entire tree. Win32 is
  limited to window lifecycle, DPI notifications and the message pump.
- WinUI sidebar selection retains menu controls and animates only the content
  canvas for 180 ms; unchanged selections do not restart it. Reduced motion
  disables the content animation. Shared sidebar padding is not applied twice.
- Windows navigation retains both pages until native fade/slide completion. The
  outgoing page stays opaque underneath the incoming page. WidgetSamples places
  its sidebar outside the navigation stack, so switching Home/Cart keeps the same
  sidebar and menu objects. Page motion suppresses the separate sidebar entrance.
- Radio buttons have native groups scoped to their logical parent. Checked events
  synchronize pointer, keyboard and accessibility selection with managed state.
- Linux has GTK navigation presentation with retained-transition runtime checks;
  platform behavior and animation implementations differ. Native GTK sidebar
  replacement is not yet implemented.
- Compilation of `Platform/Windows/**/*.cs` and `Platform/Linux/**/*.cs`,
  plus the corresponding `DOTNATIVE_WINDOWS` / `DOTNATIVE_LINUX` symbols.

## Limits

Native service plugins are supported through the documented desktop plugin path.
Platform-targeted C# plugins use the opt-in NativeAOT bindings path; this does not
grant them ownership of the renderer UI thread. General native-view plugin parity,
installers and public runtime package distribution remain incomplete.
The WinUI runtime is mandatory and is published by the CLI beside the native
host. There is no Win32-control fallback. The first full WinUI backend rejects
embedded/variable fonts, non-linear gradients, image tint and shadows before
committing the model; these need WinUI ports. Linear gradients and background
images use WinUI brushes; per-edge border decoration uses WinUI SVG images.
Basic colors, borders, radius, opacity, transforms, rich text, image fit, native
inputs and scrolling are implemented. Advanced IME and keyboard policy parity,
nested scrolling and per-monitor DPI need broader validation.

`ListView` is virtualized by default and keeps only viewport/overscan rows mounted,
including automatic heights and stable-key anchoring. The Windows implementation
uses WinUI ScrollViewer/Canvas rather than the former HWND container pool. This
recycles compatible layout/text/button row subtrees; it is not yet an
ItemsRepeater-owned full item source or a stateful form-row recycler.

## Renderer verification

`desktop.yml` builds on Windows/Linux. Windows publishes the required WinUI
NativeAOT runtime and exercises create, native measure, layout, Button automation,
update and deletion, plus rapid tab selection, retained menu identity, reduced
motion and sidebar content offsets. These checks do not establish absence of
visual flicker in a packaged WidgetSamples build. Old Win32 pixel/navigation results are historical evidence,
not verification of the new renderer. Run smoke checks on the target OS:

```sh
cargo build --release --locked --manifest-path native/core/Cargo.toml --features desktop,dev-host --bin dotnative-desktop
# Windows (publish runtime next to the executable first):
dotnet publish native/winui/DotNative.WinUI.csproj -c Release -r win-x64 -o native/core/target/release
native/core/target/release/dotnative-desktop.exe --smoke
# Linux with a virtual display:
xvfb-run -a dbus-run-session -- native/core/target/release/dotnative-desktop --smoke
```

The actual WidgetSamples navigation regression is opt-in through the environment
variable DOTNATIVE_WINUI_NAVIGATION_TEST=1. It selects Light/System/Dark through
native radio accessibility providers, checks that their labels fit inside the actual
native control bounds and that sidebar text/icons contrast with its themed surface,
exercises header buttons and the sidebar invocation callback for twelve
transitions, preserves a nonzero Home scroll offset, and checks animation rendering callbacks for retained visible pages
and a stable root/sidebar. It also checks scoped controls are released.
Run tests/native/run-winui-navigation.ps1 with AppDirectory pointing to a bundled
preview and OutputDirectory pointing to the evidence directory.
Native leaf measurement uses an invisible host in the XAML island so control
templates resolve before measurement. Protocol padding and borders are excluded
from native intrinsic measurements because Taffy already accounts for them.
This check covers navigation regressions.

The Windows runtime is initialized before registering or creating the host window,
so its callbacks retain the self-contained WinUI activation context. The window
regression (`DOTNATIVE_WINUI_WINDOW_TEST=1`, enabled by the PowerShell runner)
checks input-factory lookup from the host callback and exercises the native move
loop and resize. Sidebar selection delegates transitions to an existing navigation
host; it does not start a competing content-translation animation.

The WidgetSamples regression also opens the automatic-height 10,000-row list,
scrolls rapidly in both directions, and checks rendered viewport coverage and
bounded mounted rows on composition frames. This covers a finite tested scroll
rate; it does not promise zero latency for arbitrary jumps beyond the cache.

## Studio desktop commands in RC6 development builds

Use **File → Open Project** to choose a .csproj, **Open Folder** to browse a source directory, or **New Project** to create an app from the bundled template. The Browse button selects a parent directory. Studio remembers the new project and opens App.cs.

| Command | macOS | Windows and Linux |
| --- | --- | --- |
| New Project | Command+N | Ctrl+N |
| Open Project | Command+O | Ctrl+O |
| Open Folder | Command+Shift+O | Ctrl+Shift+O |
| Save | Command+S | Ctrl+S |
| Undo / Redo | Command+Z / Command+Shift+Z | Ctrl+Z / Ctrl+Shift+Z |
| Code | Command+Shift+K | Ctrl+Shift+K |

Edits stay in memory until Save. The framework supplies the menu bar and keyboard shortcuts. File and directory dialogs use [FilePicker](native-plugin-packages.md#filepicker-in-rc6-development-builds).
