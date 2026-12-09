# Windows/Linux production host: design and task list

Status: **not implemented.** Windows and Linux can show UI only through the
development transport: Rust feature `dev-host` plus a separate managed process
(`tools/DotNative.DevHost`) over authenticated loopback TCP (see
`native/core/src/dev_host.rs`). `Cargo.toml` says that feature is never enabled
in packaged release runtimes, so there is **no supported production path for
Windows or Linux yet**. This document says what an in-process host needs,
modelled on the Apple and Android `managed-host` path. It lists the work in
order.

## Why this was not implemented in the transport-hardening change

The change touches several areas that other work streams own:
`platform/desktop/{windows,linux}.rs`, the `lib.rs` feature gates, the
`[[bin]]` required features, `eng/ManagedBootstrap.cs`, the Bindings MSBuild
targets and CLI publishing. It also needs on-device validation on Windows (WinUI)
and Linux (GTK 4), which a macOS workstation cannot provide. A partial
implementation would look like a release path without being one.

## How Apple and Android work today (reference)

1. The application is a managed executable: NativeAOT on device, or
   CoreCLR/Mono with `--runtime managed`.
2. `eng/ManagedBootstrap.cs` `Initialize()` registers a versioned callback table
   (`dotnative_register_managed_host`, version 2: start, resize, tick, stop,
   activity, theme, accessibility, insets). The table points at
   `[UnmanagedCallersOnly]` methods in `packaging/DotNative.App/tools/AppEntry.cs`.
3. Rust is built with `--features managed-host` (`native/core/src/managed_host.rs`).
   It exports the `dotnative_app_*` C ABI by forwarding to those callbacks.
4. On Apple, the platform runner `main.m` is compiled with
   `-Dmain=dotnative_runner_main` and linked into the managed executable. The
   managed `Main` calls `Initialize()` and then `dotnative_runner_main`, which
   owns the OS event loop and calls `dotnative_app_*` on the UI thread. P/Invokes
   resolve against the main program (`__Internal` / `GetMainProgramHandle`).
5. Commands go from managed code to `flush_commands` in the same process, with no
   socket and no secret.

## What blocks the same shape on Windows/Linux

| Gap | Where | Detail |
| --- | --- | --- |
| Desktop platform calls the development transport directly | `platform/desktop/windows.rs` (`run_preview`, `use crate::dev_host`), `platform/desktop/linux.rs` | Calls `dev_host::dotnative_app_*` and `dev_host::tick(emit_frame)` as Rust paths, so the module cannot compile without `dev-host`. |
| Frame pulse has no managed-host equivalent | `dev_host::tick(emit_frame)` vs `AppEntry.Tick` | The desktop frame clock (`windows/frame_clock.rs`) separates input ticks from vsync frame ticks. `AppEntry.Tick` advances animation on every tick. The callback ABI needs a frame flag or a `frame` callback (callback table version 3). |
| Binary target requires `dev-host` | `Cargo.toml` `[[bin]] dotnative-desktop` `required-features = ["desktop", "dev-host"]` | A production build cannot be the Rust bin. The managed executable must own `main`, as on Apple. |
| No `dotnative_runner_main` for desktop | `platform/desktop/mod.rs` | `run_preview(smoke)` must be exported as `#[no_mangle] extern "C" fn dotnative_runner_main(argc, argv) -> i32` under `managed-host`. |
| Bootstrap is Apple/Android-only | `eng/ManagedBootstrap.cs` | Uses `__Internal`, or `core` on Android. Windows NativeAOT needs `DirectPInvoke core` plus `NativeLibrary core.lib`. Linux needs `libcore.a` (static) or `libcore.so` (managed runtime). Needs `DOTNATIVE_WINDOWS` and `DOTNATIVE_LINUX` branches. |
| Two NativeAOT runtimes on Windows | `native/winui` (`PublishAot`, `OutputType=Library`), loaded by `windows/winui.rs` | The WinUI bridge is already a NativeAOT DLL. An in-process NativeAOT app would add a second runtime and GC heap. Either accept that (supported, but doubles the runtime cost) or compile `RendererBridge.cs` into the app image and resolve its exports from the main program. Measure before choosing. |
| Plugins | `DesktopPlugins.cs`, `register_plugins` | Plugin archives are linked into the Rust bin today. They must be linked into the managed executable's native link step instead. |
| Packaging | `tools/DotNative.Cli` (`publish`), `packaging/` | There is no `publish windows\|linux`. It needs RID-specific NativeAOT publish, native link inputs, the WinUI bridge/runtime payload, app manifest/DPI settings, MSIX or zip (Windows), and AppImage/Flatpak/tarball with GTK 4 dependency metadata (Linux). |
| Diagnostics | `windows_subsystem = "windows"` | The managed executable needs the same file plus `OutputDebugString` sink. `dev_host_support.rs` already has one for the runner; managed code needs a matching `ReportError` branch. |

## Proposed design

* **Process model:** one process. The managed NativeAOT executable owns `Main`.
  It calls `ManagedBootstrap.Initialize()`, then `dotnative_runner_main`
  (exported by `core` with features `desktop,managed-host`). That function runs
  the existing Win32/WinUI or GTK loop. No TCP, port or token exists in release.
* **Rust:**
  1. Add `platform::desktop::app` (a small facade) that calls the
     `dotnative_app_*` C ABI. In `dev-host` builds those come from
     `dev_host.rs`; in `managed-host` builds they come from `managed_host.rs`.
     Replace every `dev_host::` path in `windows.rs`/`linux.rs` with the facade.
  2. Replace `dev_host::tick(emit_frame)` with `dotnative_app_tick()` plus a new
     `dotnative_app_frame()` (dev-host: queues the kind-9 pulse; managed-host:
     callback table v3 `Frame`). Bump the `dotnative_register_managed_host`
     version to 3 and update Apple/Android bootstraps together. Keep v2 accepted
     until those land.
  3. Export `dotnative_runner_main` from `platform/desktop/mod.rs` under
     `managed-host`. Keep `dotnative-desktop` (dev-host) unchanged for preview.
  4. `lib.rs` already rejects `dev-host` together with `managed-host`. Add a
     CI job that builds `--features desktop,managed-host` on Windows and Linux.
* **Managed:** add `DOTNATIVE_WINDOWS`/`DOTNATIVE_LINUX` branches to
  `ManagedBootstrap` (resolver: main program for NativeAOT static link; `core`
  shared library for CoreCLR) and to `AppEntry.ReportError` (log file under
  `%LOCALAPPDATA%\DotNative\Logs` or `$XDG_STATE_HOME/dotnative/logs`, plus
  `OutputDebugString`).
* **Build:** extend `eng/DotNative.Bindings.targets` with Windows
  (`core.lib`, `ws2_32`, `bcrypt`, `userenv`, `ntdll` system libs as Rust
  requires) and Linux (`libcore.a`, `pkg-config --libs gtk4`) link items.
  Add `dotnative publish windows|linux`.

## Task list

1. [ ] Rust: desktop `app` facade; remove direct `dev_host::` paths from
       `windows.rs`/`linux.rs` (no behaviour change; `--features desktop,dev-host`
       stays green).
2. [ ] Rust + managed: callback table v3 with `frame`; `AppEntry.Frame` advances
       animation; Apple/Android bootstraps register v3.
3. [ ] Rust: `dotnative_runner_main` for desktop under `managed-host`; CI builds
       `desktop,managed-host` on windows-latest and ubuntu-latest.
4. [ ] Managed: `ManagedBootstrap` Windows/Linux resolver + `ReportError` sinks.
5. [ ] MSBuild: Windows/Linux NativeAOT link inputs and plugin archive linking.
6. [ ] Decide on the WinUI bridge: separate NativeAOT DLL or the same image.
       Measure startup and working set with `benchmarks/windows`.
7. [ ] CLI: `dotnative publish windows|linux` producing a self-contained folder;
       then MSIX/zip and AppImage/tarball packaging.
8. [ ] Tests: port `tests/native/run-linux-interactions.sh` and
       `run-winui-navigation.ps1` to the published executable (no DevHost); keep
       the preview variants.
9. [ ] Docs: update `platform-support.md` and `desktop-preview.md` once a
       published desktop app passes those tests.
