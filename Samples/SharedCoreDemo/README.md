# Cove · SharedCoreDemo

**Bring your own application core. Build your native UI once.**

Cove supports a local demo and [a real LAN room](LIVE.md). Rust owns a small inbox. One C# component renders it with DotNative native controls. A terminal client uses the same Rust crate without loading .NET. By default each process starts a separate simulated session. Opt into Cove Live to exchange messages through a Rust server.

![Cove on Windows with a sent message and unread conversations](cove-windows.jpg)

On Apple Silicon, [switch the local core between Rust, Go and C++](cores) without editing the C# component or the interop code. Rust remains the default and provides the live client.

## Try it

Run commands from the repository root. Use the pinned Rust toolchain (1.94.0). On Windows use an x64 Visual Studio developer shell with the C++ workload and Windows SDK. The CLI alone needs no .NET installation.

~~~sh
cargo run --release --locked --manifest-path Samples/SharedCoreDemo/Cargo.toml -p cove-cli
~~~

Wait for Online, enter `send 1 Hello from the terminal`, then `list`. Leave the prompt idle for seven seconds to see a background delivery. Use `status` and `quit`.

For Windows x64, install the repository .NET 10 SDK and run the in-process NativeAOT build.

~~~powershell
dotnet run --project tools/DotNative.Cli -- publish windows --project Samples/SharedCoreDemo/dotnative-app
& ./Samples/SharedCoreDemo/dotnative-app/artifacts/publish/win-x64/SharedCoreDemo/SharedCoreDemo.exe
~~~

Distribute the generated ZIP or the complete application folder. The MSBuild target runs Cargo for the chosen architecture. The desktop package contains Cove's own shared library alongside DotNative's renderer. Use the repository CLI with `--bindings` for development or `publish` for distribution. This example targets the in-process host.

1. Watch Mira’s conversation update automatically. The worker connects after 600 ms, then delivers every six seconds. After seven deliveries the next tick goes offline for four seconds.
2. Select Jon to clear his badge. Search for Lea. The core filters by name while keeping the open thread and its original ID.
3. Send a blank message or more than 280 Unicode scalar values. Rust rejects it and the composer keeps the draft. Send a valid message to update the thread and preview together.
4. Resize below 740 logical pixels. Back returns to the inbox. [See the narrow Windows capture](cove-narrow.jpg).

## Platform evidence

| Target | Evidence in this checkout |
| --- | --- |
| Windows 11 x64 | NativeAOT package built and run. Verified loading, delivery, unread badges, selection, sending, filtering and narrow navigation. |
| Android ARM64 | Pixel 7, NativeAOT debug APK for send checks and Release APK for startup, scrolling and sustained deliveries. |
| iOS ARM64 | iPhone 13, development-signed NativeAOT. Verified launch and the conversation screenshot on hardware. The first bubble clips its second line. |
| iOS simulator ARM64 | iPhone 17 Pro. Verified launch, conversation and background delivery. |
| macOS ARM64 | Verified local signing, narrow and wide layouts, search and send. |
| Linux ARM64 | GTK 4 on Wayland. Verified launch, filtering, empty-message validation and send in a separate Sway session. Linux x64 remains unverified. |

## Package the offline demo on Apple Silicon

Close any running Mac bindings session, then run `Samples/SharedCoreDemo/package-mac.sh` from the repository root. The script uses the CLI's NativeAOT bindings build, verifies the app and checks its signature again after extracting the ZIP. The last line prints the archive path. Unzip and open `SharedCoreDemo.app` locally.

This local build uses the simulated Rust inbox even when LAN variables are exported. It has no Developer ID notarization. For the connected demo use [Cove Live](LIVE.md). Cove uses the bindings host on macOS. The standalone `publish mac` command expects a different project layout with a pre-existing AppKit runner.

## Run with the DotNative CLI

On a matching host install the [platform prerequisites](../../docs/getting-started.md), the target Rust standard library and the required .NET workloads. Run from the repository root. The project prepares the ignored Platform directory from the repository template during the build. Do not edit generated runners. Use an ARM64 Android device or emulator with SDK 36, NDK 29 and JDK 17. Android NativeAOT is experimental. For Apple builds use Apple silicon with Xcode. Select a simulator or a paired, unlocked iPhone with Developer Mode enabled. The phone needs a development certificate and provisioning profile covering `dev.dotnative.cove`.

~~~sh
app=Samples/SharedCoreDemo/dotnative-app
dotnative run mac --bindings --project "$app"
dotnative devices
dotnative run ios --bindings --project "$app" --device SIMULATOR_UDID
dotnative run ios --bindings --project "$app" --device PHONE_ID --team TEAM_ID
dotnative run android --bindings --project "$app"
dotnative run linux --bindings --project "$app"
dotnative run windows --bindings --project "$app"
~~~

Without a global tool, replace `dotnative` with `dotnet run --project tools/DotNative.Cli --`. For example, on macOS run `dotnet run --project tools/DotNative.Cli -- run mac --bindings --project Samples/SharedCoreDemo/dotnative-app`.

Use the repository CLI for these changes until your installed tool includes them. Run one target at a time. Stop a console session with Ctrl+C before switching iOS targets. The CLI chooses the Rust and .NET targets from the device, preserves the phone signature and signs local Mac and simulator bundles. You can set `DOTNATIVE_APPLE_TEAM` instead of passing `--team`. Android stages Java assets from the build output. Use `--dotnet` only to select a different SDK executable.

After a default run, check the generated package with `python3 Samples/SharedCoreDemo/check-package.py mac`. Substitute `iphone`, `simulator`, `android` or `linux` on the build host. These checks cover local development artifacts. Store distribution requires separate signing and validation.

## Who owns what

- [core](core/src/lib.rs) defines models, validation, selection, unread counts, filtering, connection transitions and worker notifications. A mutex serializes commands and reads. Dropping the core signals and joins its worker.
- [rust-cli](rust-cli/src/main.rs) uses the crate directly. It prints events while waiting for input.
- [cove.h](core/cove.h) defines the C ABI. [ffi.rs](core/src/ffi.rs) provides one observer and immutable, explicitly released snapshots. The simulation retains full history. The LAN server and client each retain the latest 200 messages. The view includes all matching summaries and only the latest 40 messages of the selected thread. There is no pagination or persistence.
- [Core.cs](dotnative-app/Core.cs) uses [generated LibraryImport declarations](bindings/CoveNative.g.cs) and a static unmanaged callback. See [regeneration and verification](cores/README.md#regenerate-the-bindings). The callback coalesces invalidations and posts to IUiDispatcher. It never reads the locked store. The UI copies UTF-8 spans before releasing the snapshot in a finally block.
- [App.cs](dotnative-app/App.cs) retains a render snapshot, draft, search input, scroll position and error text. It never appends a message or computes unread counts. DotNative disposes the root, which unsubscribes before freeing the GCHandle. Queued work checks for disposal.

### Reusing message bubbles

Cove keeps one DotNative component per message in the latest snapshot. The first message has index `Total - Messages.Length` because the store only appends. When a batch arrives, the UI retains components in the overlap if the conversation, position, text and sender match. A repeated body can occur at several positions. Switching conversations discards the previous set. A viewport change recalculates bubble widths. For a store that inserts or deletes history, use stable message IDs instead of positions.

Run `cargo test --release --manifest-path Samples/SharedCoreDemo/Cargo.toml` for domain and subscription tests. See [measurements and interop tests](benchmarks/README.md) for NativeAOT commands and results. The default mode runs without a server. The live mode uses the same C ABI and DotNative APIs.
