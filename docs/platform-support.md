# Support matrix and evidence

This is a capability/evidence matrix, not a production certification. CI results
apply to their exact commit. Physical hardware, emulators and build-only checks
are different evidence. Windows and Linux use the existing WinUI 3 and GTK 4 adapters; no Winio
or Qt migration has been implemented.

| Platform | Current implementation | Evidence available | Important limits |
| --- | --- | --- | --- |
| macOS | AppKit controls, NSSplitViewController/NSTableView sidebar, Apple Silicon executable or .app bundle | Apple Silicon interactive demo; native focus/navigation/font CI | Intel run path unverified; no notarized installer |
| Windows | WinUI 3 controls, text measurement, scrolling and NavigationView; native OS-window shell. Standalone in-process app via `dotnative publish windows` | WinUI native create/measure/layout/invoke/update/delete smoke passed in Windows 11 ARM64 VM with x64 renderer. Published Counter and WidgetSamples passed a scripted UI Automation smoke test (clicks, plugin fixture, single process, no TCP socket, exit code 0) on Windows 11 ARM64 (Parallels VM); the `desktop-publish` CI job runs it on Windows x64 | Standalone publish defaults to a folder with optional self-extracting EXE: no MSIX, installer or code signing; two NativeAOT runtimes in one process; Rust required for source builds and static plugins; build on Windows only. Advanced-style migration remains incomplete; physical ARM64, DPI/IME/accessibility need broader coverage; old Win32 results do not validate WinUI |
| Linux | GTK4 controls and composed sidebar. Standalone in-process app via `dotnative publish linux` | Ubuntu ARM64 UTM demo; Ubuntu x64 GTK interaction/plugin CI. Published Counter and WidgetSamples passed an AT-SPI/X11 smoke test (clicks, plugin fixture, single process, no TCP socket, exit code 0) on Ubuntu 24.04 arm64 in a container under Xvfb; the `desktop-publish` CI job runs it on Ubuntu x64 | Standalone publish is an unpackaged folder and archive: optional AppImage via appimagetool, no Flatpak or deb; needs GTK 4.8+ on the target; Rust required for source builds and static plugins; tested under X11, not Wayland. No Qt/KDE or libadwaita sidebar adapter; no claim of matching every desktop's visual language |
| iOS | UIKit, native navigation and UITabBar | ARM64 simulator demo, bottom-bar show/hide and build checks | Physical-device distribution/signing is not covered by simulator evidence; no App Store release proof |
| Android | Android Views, Material BottomNavigationView | ARM64 emulator demo; targeted bottom-bar runtime test including system-inset placement | Platform .NET binding NativeAOT path experimental; SDK asset versions pinned; no broad device/OEM coverage |

## Update the Android classes of an existing project

A project keeps its own copy of the Android host in `Platform/Android`. The native core calls these classes by name, so
both must come from the same release. From 0.1.0-rc.7 a build with another copy stops with `DNANDROID001` and prints the
command that copies the matching classes, for example:

```bash
cp ~/.nuget/packages/dotnative.app/0.1.0-rc.7/tools/AndroidRunner/*.java \
  Platform/Android/app/src/main/java/com/dotnative/runtime/
```

Do not edit files in that folder. Settings of the application belong in `AndroidManifest.xml` and `build.gradle`, which
the command leaves alone. A `Text` is no longer a `TextView` since this release, so code that searches the Android view
tree for one must use accessibility nodes instead.

## 32-bit Android phones

Some entry-level phones, for example the Redmi A3, run a 32-bit Android on a 64-bit processor. When
`adb shell getprop ro.product.cpu.abilist` does not list `arm64-v8a`, build for `linux-bionic-arm`:

```bash
dotnet run -r linux-bionic-arm -p:DisableUnsupportedError=true
```

The command builds an `armeabi-v7a` application, installs it and starts it. `linux-bionic-arm64` stays the default
for every other phone. An APK holds one architecture, so publish one APK for each.

- Tested on a Redmi A3 (Android 16, 4 GB).
- `dotnative run android` with hot reload and applications that target `net10.0-android` need a 64-bit Android, because
  the .NET Android SDK has no NativeAOT runtime for 32-bit ARM.
- A plugin with Kotlin or Java sources must accept every `linux-bionic-` runtime identifier in its targets file. A plugin
  that names `linux-bionic-arm64` only is left out of a 32-bit application.
- A Rust core or another native library of your own must be built for `armv7-linux-androideabi` as well.
- Projects created before this release need `Platform/Android/run.sh`, `Platform/Android/app/build.gradle` and the
  `linux-bionic-arm` property group of the `.csproj` file from the current template.

## First-party plugin support

The framework targets five platforms, but a public API or generated plugin
scaffold is not proof that an implementation exists. Current first-party service
coverage is deliberately narrower:

| Plugin/capability | Android | iOS | macOS | Windows | Linux |
| --- | --- | --- | --- | --- | --- |
| `DotNative.FilePicker` | System document provider | UIKit document picker | AppKit `NSOpenPanel` selected a fixture and read its stream in the Apple Silicon app preview | Windows 11 ARM64 `IFileOpenDialog` selected a fixture; native handler read and released its stream | GTK4 4.8.3 dialog selected a fixture and read its stream in a Debian 12 ARM64 Xvfb preview; NuGet manifest discovery and archive build verified |
| `DotNative.DeviceInfo` | Unsupported, throws | iOS major version | Unsupported, throws | Unsupported, throws | Unsupported, throws |
| `DotNative.SecureStorage` | DataStore + Tink + Android Keystore; Kotlin compilation verified, device runtime unverified | Native Keychain; Swift compilation verified, device runtime unverified | Keychain CRUD, enumeration, deletion and separate-process persistence runtime-tested | Credential Manager CRUD and separate-process persistence runtime-tested | Secret Service/libsecret CRUD, enumeration and separate-process persistence runtime-tested on Debian 12 ARM64 with GNOME Keyring |
| `DotNative.Preferences` | SharedPreferences source | UserDefaults source | UserDefaults channel with local file fallback. Earlier JSON store tested | JSON file, typed values, concurrent access runtime-tested | JSON file, typed values and concurrent access runtime-tested on Debian 12 ARM64 |
| `DotNative.Paths` | API/package reserved; implementation absent | API/package reserved; implementation absent | Runtime-tested | Runtime-tested | Runtime-tested on Debian 12 ARM64 |
| `DotNative.Launcher` | API/package reserved; implementation absent | API/package reserved; implementation absent | Local-only HTTP URI handed to `/usr/bin/open` and the OS handler started | Local-only HTTP URI handed to the Windows shell URL association | `xdg-open` launched Netsurf under Xvfb with a `BROWSER` override; default desktop association remains unverified |
| `DotNative.Connectivity` | API/package reserved; implementation absent | API/package reserved; implementation absent | Snapshot, initial watch event and cancellation cleanup runtime-tested; network-change event unverified | Snapshot, initial watch event and cancellation cleanup runtime-tested; network-change event unverified | Snapshot, initial watch event and cancellation cleanup tested on Debian 12 ARM64; network-change event unverified |
| `DotNative.LocalDatabase` | API/package reserved; implementation absent | API/package reserved; implementation absent | SQLite CRUD, queries and transaction rollback runtime-tested | SQLite CRUD, queries and transaction rollback runtime-tested | SQLite CRUD, queries and transaction rollback runtime-tested on Debian 12 ARM64 |

The [1.0 audit](https://github.com/kantagara/DotNative/blob/main/docs/production-roadmap.md)
tracks independent public repositories, package revisions and outstanding device checks.
Mobile Preferences and SecureStorage have native implementations. Recheck both
after restarting the signed app on each device. Paths, Launcher, Connectivity
and LocalDatabase remain desktop-only in the inspected sources.
Use SecureStorage for secrets. An unavailable protected store raises an error.
The following historical validation results apply to the versions exercised.

A validation host referencing these six packages published and ran as macOS
ARM64 NativeAOT; it exercised Paths, typed Preferences, a Connectivity snapshot,
SQLite transactions, and Keychain. Windows 11 ARM64 passed the corresponding
managed runtime checks and published and ran the validation host as NativeAOT
after installing the .NET 10 SDK; its output confirmed all six service checks.
The Windows publish emitted NuGet advisory NU1903 for `SQLitePCLRaw.lib.e_sqlite3`
2.1.10. On Linux ARM64, all six managed packages built
without warnings; the validation host passed under both the .NET 9 JIT and Linux
ARM64 NativeAOT, including GNOME Keyring CRUD, enumeration and separate-process
persistence. Launcher dispatched a loopback-only HTTP URL through the OS URL
association on macOS and Windows. Linux `xdg-open` launched Netsurf under Xvfb
with an explicit `BROWSER` override; the desktop's default browser association
was not tested. Connectivity returned its initial watch snapshot and cleaned
up on cancellation on all three desktop OSes; an actual network-change event
was not simulated. GTK4 FilePicker package discovery generated a native archive with
the exported registration symbol. A separate Debian 12 ARM64 Xvfb app preview
opened the real GTK4 dialog, selected a fixture, and read its expected bytes
through the managed stream API with a NativeAOT DevHost. Apple Silicon AppKit
preview and Windows 11 ARM64 Win32 harness runs also selected files and read
their expected bytes. The Windows Rust renderer and WinUI NativeAOT renderer
both built and started in the VM, but its preview session did not expose the
modal picker to UI automation, so the full Windows preview-to-managed-stream
flow remains unconfirmed. The Linux UI run used Xvfb, not a physical desktop.

In the RC6 development branch, the bundled FilePicker exposes scoped, read-only
streams through `PickAsync` and `PickManyAsync`. Desktop apps can request a local
path with `PickFilePathAsync` or `PickFolderAsync`. Use `PickFilteredFilePathAsync` for filtered Open
and `PickSaveFilePathAsync` for a Save As destination. Paths do not persist access
grants. The Windows
native plugin was exercised directly in an ARM64 Win32 harness. A later full
preview attempt built the Rust renderer and WinUI NativeAOT renderer, but the
VM did not make the modal dialog discoverable to the automation process. Its
modal native dialog cannot be dismissed by cancellation until it returns. Missing presenters and remote
renderer/host OS mismatches must report errors. See the package README for
evidence.

Third-party native integrations require their own platform matrices, permissions,
SDK dependencies and validation evidence.

## Cross-platform limits

- `ListView` is virtualized by default and mounts a bounded viewport plus overscan,
  supports automatic row heights, stable keys and scroll anchoring on all five
  platforms. Container reuse and full cross-item content recycling are distinct;
  see [virtual lists](virtual-lists.md) for backend details and current limits.
- Styling and navigation differ by adapter. Native presentation may intentionally
  vary by OS release. See `adaptive-navigation.md` for exposed sidebar options.
- Native views, textures and external SDK build inputs need their own validation. See `plugin-authoring.md` for the current contract.
- Published Windows and Linux applications (`dotnative publish`) run in one
  process with no loopback transport. Development hot reload (`dotnet run`,
  `run --hot-reload`) still uses a renderer plus managed host pair over loopback.
  These are different configurations; see
  [Windows and Linux desktop](desktop-preview.md#publishing-a-standalone-application).
- General accessibility, assistive-technology interaction, IME composition and
  multilingual text need more platform/device testing than the existing checks.
