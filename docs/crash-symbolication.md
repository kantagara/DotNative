# Crash diagnostics and symbolication

DotNative's Rust core is built with `panic = "abort"` in release. A panic in the
core therefore ends the process. This guide covers what the runtime logs before
that, where the debug symbols come from, and how to symbolicate a native crash
report.

## Read an Apple crash locally

On an Apple Silicon Mac, use the exact unstripped ARM64 executable from the affected build.

```sh
dotnative crash Counter.ips --binary ./Counter
```

The CLI checks the image UUID and uses `atos` to resolve the faulting thread locally. NativeAOT names can remain mangled. For managed errors crossing the native boundary, check the entry point and C# exception stack in the logs under `~/Library/Logs/DotNative/`.

## What the runtime reports

- **Rejected or fatal flushes.** `dotnative_flush` returns `FLUSH_REJECTED` or
  `FLUSH_FATAL`. `dotnative_last_error` returns the message with its context
  appended, for example:

  ```text
  command batch rejected: Tree("unknown node ID") [command #3 Text(77, "Hello"), node 77]
  ```

  The context gives the zero-based command index in the batch, the start of
  that command (at most 96 characters, so image and font payloads are never
  printed), and the node ID. Validation that runs after the command loop
  (unreachable nodes, invalid navigation, measurement, layout overflow) reports
  only the node. The Skia layout session (`dn_skia_error`) appends the same
  context.
- **Panics.** `core::diagnostics::install_panic_hook()` runs once per process. It
  is called from `initialize`, `dotnative_flush` and `dn_skia_create`, and later
  calls do nothing. On a panic it writes one line to stderr:

  ```text
  DotNative panic: <message> at src/engine.rs:812:17 on thread 'main' [command #0 Children(4, [5, 6…, node 4]
  ```

  It then calls the previously installed hook, so `RUST_BACKTRACE=1` still prints
  a backtrace. In release the process then aborts (`SIGABRT`), and the OS crash
  report holds the native stack. In debug builds, panics caught at the FFI
  boundary are returned as `FLUSH_FATAL`, and the message includes the location.
- In Rust, `core::diagnostics::context()` returns the same context as a value
  (`ErrorContext { command_index, command, node }`). The public `Error` enum is
  unchanged, so existing `matches!(e, Error::Tree(_))` code keeps working.

On Android, stderr is not sent to logcat by default. The abort still produces a
tombstone with the native stack. Symbolicate that stack as described below.

## How release builds carry symbols

`native/core/Cargo.toml` and `native/skia-layout/Cargo.toml` both set:

```toml
[profile.release]
debug = "line-tables-only"   # file:line and inlined frames, no types or variables
split-debuginfo = "packed"   # separate debug file per linked artifact
strip = "none"               # keep the symbol table in the shipped library
```

Each platform produces:

| Artifact | Debug information | Where it ends up |
| --- | --- | --- |
| Apple dylib (`libdotnative_skia_layout.dylib`, macOS `cdylib`) | `<lib>.dylib.dSYM`, written by `dsymutil` next to the dylib under `target/<triple>/release/deps/`, with a symlink in `release/` | Archive the dSYM with the build and upload it to your crash service. |
| Apple staticlib (`libcore.a` for iOS) | DWARF stays inside the archive's object files | Xcode's `dsymutil` collects it into the app's `.dSYM` when it links the app. Enable `DEBUG_INFORMATION_FORMAT = dwarf-with-dsym`. |
| Android `.so` (`aarch64-linux-android`) | Symbol table and `.debug_line` stay in the `.so`. The rest goes to `<lib>.dwp` beside it. | AGP strips the APK/AAB copy and can keep the unstripped `.so` in `native-debug-symbols.zip` (`android.buildTypes.release.ndk.debugSymbolLevel = "FULL"`). Upload that `.so`, plus the `.dwp` if your tooling reads it, to Play Console or Crashlytics. |
| Windows `.dll` | `.pdb` next to the DLL | Publish it to your symbol server. |

Size impact, measured on macOS arm64 for `libdotnative_skia_layout`: the dylib
grows from 1.44 MB to 1.62 MB because the symbol table is kept. The packed dSYM
is about 22 MB and does not ship with the app. The staticlib grows because its
objects carry line tables. The app's final link strips them, so the shipped
binary size is unaffected.

If you need the smallest possible binaries and do not need native crash
reports, override at build time:

```bash
CARGO_PROFILE_RELEASE_DEBUG=0 CARGO_PROFILE_RELEASE_STRIP=symbols cargo build --release
```

On Android, some tooling expects one self-contained unstripped `.so` instead of
a `.so` plus a `.dwp`. In that case build with
`CARGO_PROFILE_RELEASE_SPLIT_DEBUGINFO=off`.

## Symbolicating

The debug file must match the crashing binary exactly. Keep the dSYM, `.dwp`,
unstripped `.so` or `.pdb` from the same build, and match them by UUID or
build ID:

```bash
# Apple: UUIDs must match between the binary in the report and the dSYM.
dwarfdump --uuid libdotnative_skia_layout.dylib path/to/libdotnative_skia_layout.dylib.dSYM

# Android/Linux: GNU build ID.
readelf -n libcore.so | grep 'Build ID'
```

**iOS/macOS.** Xcode Organizer and most crash services symbolicate
automatically once the dSYM is uploaded. To do it by hand, take the load
address and the frame address from the report:

```bash
atos -arch arm64 -o App.app.dSYM/Contents/Resources/DWARF/App \
     -l 0x104000000 0x10402a3c4
# -> dotnative_core::engine::Model::apply (in App) (engine.rs:812)
```

**Android.** Use `ndk-stack` with the directory that holds the unstripped
`.so`:

```bash
adb logcat -d | $ANDROID_NDK_HOME/ndk-stack -sym path/to/unstripped/arm64-v8a
# or resolve one address (pc offset from the tombstone)
$ANDROID_NDK_HOME/toolchains/llvm/prebuilt/*/bin/llvm-symbolizer \
    --obj=libdotnative_core.so 0x2a3c4
```

**Windows.** Open the dump in WinDbg or Visual Studio with the `.pdb` on the
symbol path (`.sympath+ C:\symbols`).

Check the result with the line the panic hook logged. The `file:line` of the
top Rust frame should match the location it printed.
