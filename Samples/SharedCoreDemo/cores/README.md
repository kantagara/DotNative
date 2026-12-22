# One DotNative inbox with three application cores

Choose Rust, Go or C++ at build time on Apple Silicon. Each implementation owns the five conversations, unread counts, selection, filtering, send validation, connection changes and a background delivery worker. All three use the same [C ABI](../core/cove.h), [managed bridge](../dotnative-app/Core.cs) and [DotNative UI](../dotnative-app/App.cs). The framework renderer still uses Rust in every build.

## Run the demo

Use the repository .NET 10 and Rust toolchains and Xcode. Go needs cgo. C++17 uses ICU headers for UTF-8 decoding. Install with `brew install go icu4c` or set `ICU_INCLUDE` to the directory containing `unicode/utf8.h`. From the repository root run one command at a time.

~~~sh
unset COVE_SERVER COVE_KEY COVE_WORKLOAD
app=Samples/SharedCoreDemo/dotnative-app
COVE_CORE=go dotnet run --project tools/DotNative.Cli -- run mac --bindings --project "$app"
COVE_CORE=cpp dotnet run --project tools/DotNative.Cli -- run mac --bindings --project "$app"
COVE_CORE=rust dotnet run --project tools/DotNative.Cli -- run mac --bindings --project "$app"
~~~

Wait for the first delivery in Mira's thread, select Jon, send a reply and filter by name. Rust is the default. Only Rust supports [Cove Live](../LIVE.md) and the device workload. The other cores are local examples for macOS arm64. C++ filtering assumes the fixture's ASCII names. The sample holds the local history in memory and copies the latest 40 messages into each view.

## Verify the boundary

~~~sh
bash Samples/SharedCoreDemo/cores/check.sh
~~~

This builds three dynamic libraries and runs the same C assertions and one .NET 10 NativeAOT console executable against each. The UI builds above use static libraries. The C test checks borrowed strings, malformed input and a snapshot read after destruction. The managed test covers Unicode, validation, callback coalescing, worker notifications and 100 disposal cycles. The local stream injects 3,600 batches of five messages across five threads of conversation. It reads a snapshot after each batch without rendering or networking.

The harness pauses a real worker while a second thread starts disposal. It verifies that disposal waits for the callback and cancels the outstanding wait. It then drains the queued refresh. Another 32 rounds race reads, commands, dispatcher work and two disposers per core. The dispatched change count must remain stable once teardown completes.

Use an asynchronous enqueue function. It must return without waiting on the owner thread or executing the refresh inline. The managed adapter serializes native handle access, refresh delivery and disposal. A change handler may read the core on that thread. It must never synchronously wait for another thread that needs the same adapter. A snapshot already acquired may finish decoding after disposal because it owns its data. The native ABI still requires callers to serialize owner operations.

The archived timings below predate the managed teardown lock. Rerun the harness for current costs.

On 18 December 2026 all three passed on an M1 Pro with .NET SDK 10.0.405, Rust 1.94, Go 1.26.5 and Apple Clang 21. The [console log](results/interop.txt) includes five rounds of one million status reads and callbacks. The callback probe includes the cgo transition for Go. One local stream per core is a functional check. Do not infer UI performance or WebSocket throughput from its elapsed time.

## Compare the windows

Use a Python environment with Pillow and websockets 15.0.1. Allow System Events to resize the windows and allow screen capture. Keep the windows in front during the comparison.

~~~sh
set -e
unset COVE_SERVER COVE_KEY COVE_WORKLOAD
out=$(mktemp -d)
for lang in rust go cpp; do
  COVE_CORE=$lang dotnet run --project tools/DotNative.Cli -- run mac --bindings --build-only --project Samples/SharedCoreDemo/dotnative-app
  ditto artifacts/bindings-integration/build/macos/SharedCoreDemo/bin/Release/net10.0-macos/osx-arm64/SharedCoreDemo.app "$out/$lang.app"
done
~~~

In the recorded comparison the three windows matched at both capture points. Each displayed the third initial message and then the fourth message from the worker. The [capture log](results/captures.jsonl) includes SHA-256 hashes for the PNGs and main executable sizes in bytes. Window chrome, display scale and OS changes can affect exact matches. These two samples cannot prove identical behavior for every interaction.

| After connection | After the first delivery |
| --- | --- |
| ![Initial inbox](results/start.png) | ![Updated inbox](results/end.png) |

## Integrating another core

Keep the ABI small and use opaque handles. The C# bridge copies length-delimited UTF-8 and releases the snapshot in a finally block. The Go shim keeps only a cgo handle in C and allocates the whole snapshot in C memory. C++ stores owned strings in a deque so adding strings keeps earlier spans valid. Always unsubscribe before freeing the callback token. Callbacks only enqueue work because the store lock is held.

### ABI compatibility

Call `uint32_t cove_abi_version(void)` before starting the worker or passing a pointer. The generated consumer requires an exact match with `COVE_ABI_VERSION` (currently 1). Keep this bootstrap signature stable. Increment the header constant and the Rust return value together when changing required exports, calling conventions, layouts or ownership. Regenerate both projections with `bash cores/generate.sh` from the sample directory. Rebuild all libraries, including static archives.

The [managed adapter](../dotnative-app/Core.cs) rejects a mismatched dynamic library or a missing version export with `NotSupportedException`. A static link can fail earlier when a symbol is absent. The version check relies on the library reporting its contract honestly. It cannot verify struct layout independently.

On Apple Silicon, run `bash cores/check.sh` from the sample directory. The same NativeAOT binary checks Rust, Go and C++ and then loads [two incompatible libraries](../benchmarks/incompatible.c). One reports a different version and the other omits the version export. Both abort if a caller starts a worker.

### Recoverable failures

Cove guards its C exports with Rust unwind catching, Go recovery on the executing goroutine and C++ exception handlers. Commands return the additional status `COVE_INTERNAL` (6). Start returns null, status reports offline, and snapshot clears the output pointer and returns a null owner. The managed adapter checks the owner before dereferencing a view. Dispose a failed instance because a failed operation may have modified state. Void operations have no error result.

The same check script injects a poisoned Rust store, invalid Go handle and throwing C++ allocator into isolated tests. The allocator test covers startup, filtering and snapshot creation. These checks do not guarantee recovery from invalid caller pointers, callbacks that unwind, process aborts, Rust builds with panic abort, fatal runtime errors or unrecoverable allocation failures. Rust discards unknown panic payloads without running their destructor to avoid another unwind.

Before shipping, test layout and exports for every target and run sustained lifecycle and concurrency tests. Each mobile toolchain still needs packaging, signing and physical device verification. The LAN demo has separate [security and persistence limitations](../LIVE.md).

## Regenerate the bindings

Use .NET 10 and Clang on the build host. From the repository root run the following after changing [cove.h](../core/cove.h).

~~~sh
bash Samples/SharedCoreDemo/cores/generate.sh
bash Samples/SharedCoreDemo/cores/generate.sh --check
bash tests/InteropGenerator/run.sh
~~~

The macOS DotNative bindings build generates C# directly into its intermediate directory using the [registered header](../dotnative-app/Cores/cove.core.json). From the app directory, run `dotnative core list` to inspect the registration. Recreate it with `dotnative core add ../core/cove.h --platform mac`. The CLI leaves the project file unchanged. The standalone harness and other clients use the [checked-in projections](../bindings). The iOS MAUI and Avalonia projects use `__Internal`. All consumers share the same [managed adapter](../dotnative-app/Core.cs). It exposes synchronous snapshots, coalesced change notifications and `WaitForOnlineAsync(token)`. Cancellation stops one wait. Disposing the adapter stops the worker and cancels pending waits. The lifecycle test verifies concurrent waits, cancellation and disposal.

The CLI checks the generated source against the header. The independent C fixture checks the compiled ABI and runs on macOS or Linux. Native compilation and linking remain part of each core's build.
