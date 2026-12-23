# Plugin channels

DotNative channels are a separate binary transport from the UI command buffer. A service plugin is a C# package plus native source; it does not add node kinds to the renderer. Visual plugins still require a separate view-factory API.

There are two layers on that transport:

- **Typed contracts** (this page, first half). You declare an interface and its DTOs once in C#; `dotnative plugin generate` and a Roslyn source generator produce the C# client and the Swift, Kotlin and C++ protocols, codecs and registration glue. This is the recommended way to write a plugin. Step-by-step: [plugin authoring](plugin-authoring.md#write-a-typed-channel).
- **Untyped channels** ([second half](#untyped-channels)): `MethodChannel` and `EventChannel` carry codec values by hand. Typed contracts are built on them and stay wire-compatible, so a typed client can call a hand-written native handler and the reverse.

`dotnative plugin new` still scaffolds an **untyped** native plugin (a `NativeService` calling `channels.Get(...).InvokeAsync("read")`, one hand-written handler per platform). It has no contract file and no `Contracts.g.*`. To move such a plugin to a typed contract, add the interface and run `dotnative plugin generate`; nothing else in the scaffold needs to change.

## Typed contracts

A contract is an interface annotated `[NativeChannel("vendor.name", Version = 1)]` (C# calls native) or `[NativeCallback("vendor.name.host", Version = 1)]` (native calls C#), plus `record` / `record struct` / `enum` DTOs and optional `[NativeError]` exception classes.

```csharp
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DotNative.Plugins;

namespace Acme.Battery;

public enum ChargeState { Discharging = 0, Charging = 1, Full = 2 }

public sealed record BatteryStatus(double Level, ChargeState State, bool IsLow);

[NativeError("battery.unavailable")]
public sealed partial class BatteryUnavailableException : NativeChannelException;

[NativeChannel("acme.battery", Version = 1)]
[NativeThrows(typeof(BatteryUnavailableException))]
public interface IBatteryApi
{
    string DeviceModel();                                                              // sync
    Task<BatteryStatus> MeasureAsync(int samples, CancellationToken cancellationToken = default); // async, cancellable
    IAsyncEnumerable<BatteryStatus> WatchAsync(CancellationToken cancellationToken = default);    // stream
}

[NativeCallback("acme.battery.host", Version = 1)]
public interface IBatteryHost { double LowThreshold(); }                                // native calls C#
```

What is generated:

| Output | Produced by | Content |
| --- | --- | --- |
| C# | Roslyn source generator (a build analyzer; no command to run) | `internal sealed class BatteryApiClient : IBatteryApi`; `BatteryApiRegistration` with `AddBatteryApi()` (`TryAddSingleton`) and `Contract`; `BatteryHostCallback` with `Register(IPlatformChannels, IBatteryHost)` and `Contract`; one codec class per assembly; constructors for each `[NativeError]` class. The registration and callback classes are `public` when the interface is public and `internal` otherwise. No reflection, no JSON. |
| Swift | `dotnative plugin generate` | `Platform/iOS/<Plugin>.Contracts.g.swift` and `Platform/Mac/<Plugin>.Contracts.g.swift` (identical): DTO structs and enums, `struct <Name>Error: NativeChannelError`, `@MainActor protocol BatteryApi`, `enum BatteryApiChannel { static func register(_:) }`, and a `enum BatteryHost` of static host-call proxies. |
| Kotlin | `dotnative plugin generate` | `Platform/Android/<Plugin>.Contracts.g.kt`: data classes, sealed-interface enums, `class <Name>Exception`, `interface BatteryApi`, `object BatteryApiChannel`, `object BatteryHost`. Its package is `kotlinPackage` from `dotnative/plugin.json`, else the package of an existing `.kt` file in `Platform/Android`. |
| C++ | `dotnative plugin generate` | `Platform/Windows/<Plugin>.Contracts.g.hpp` and `Platform/Linux/<Plugin>.Contracts.g.hpp` (identical): structs, `enum class`, `struct <Name>Exception : dotnative::ChannelError`, `class BatteryApi`, `RegisterBatteryApi(registrar, impl)` and a `namespace BatteryHost`. Namespace: the longest common namespace prefix of the contract interfaces, else `GeneratedContracts::<Plugin>`. |
| Lock | `dotnative plugin generate` | `dotnative/contracts.lock`: generator version, each contract name, version and hash, and the SHA-256 of each generated file. |

A native file is written only for platform directories that exist (`Platform/iOS`, `Platform/Mac`, `Platform/Android`, `Platform/Windows`, `Platform/Linux`). The files sit next to the hand-written sources, so the existing `buildTransitive` globs include them. Commit them. The runtime helpers they call live in `native/plugins/{apple,android,cpp}` (`TypedChannels.swift`, `ChannelValues.kt`, `TypedChannels.kt`, `DotNativeContracts.hpp`) and are compiled with the plugin SDK.

### Naming

- The wire method name is the C# method name without a trailing `Async`, with the first letter lower-cased (`MeasureAsync` is `measure`). `[NativeMethod("name")]` overrides it.
- Wire member and parameter names are the camelCase C# name; `[NativeName("name")]` overrides them. Native identifiers are the wire names; keywords are escaped (backticks in Swift and Kotlin, a trailing `_` in C++). Wire strings are never altered.
- Names starting with `$` are reserved (`DNCH014`).
- The channel ID is derived from `name/vN` as for untyped channels. A stream method uses the event channel `name#method` at the contract version; the handshake uses `name#contract` version 1.
- A typed error `[NativeError("battery.unavailable")] class BatteryUnavailableException` becomes `BatteryUnavailableError` in Swift and `BatteryUnavailableException` in Kotlin and C++.
- `Add<Name>`, `<Name>Registration`, `<Name>Callback` and the native protocol names use the interface name without its leading `I` (when it is followed by an upper-case letter).

## Supported types

| C# | Wire | Swift | Kotlin | C++ |
| --- | --- | --- | --- | --- |
| `bool` | tag 1 / 2 | `Bool` | `Boolean` | `bool` |
| `sbyte` `short` `int` `long` | tag 3, range-checked on decode | `Int8` `Int16` `Int32` `Int64` | `Byte` `Short` `Int` `Long` | `int8_t` `int16_t` `int32_t` `int64_t` |
| `byte` `ushort` `uint` | tag 3, range-checked on decode | `UInt8` `UInt16` `UInt32` | `UByte` `UShort` `UInt` | `uint8_t` `uint16_t` `uint32_t` |
| `ulong` | tag 3, two's-complement bit pattern | `UInt64` | `ULong` | `uint64_t` |
| `float` | tag 8 (widened); decoders narrow | `Float` | `Float` | `float` |
| `double` | tag 8; decoders also accept tag 3 | `Double` | `Double` | `double` |
| `decimal` | tag 4, invariant `decimal.ToString()` text | `Decimal` | `java.math.BigDecimal` | `std::string` |
| `string` | tag 4 | `String` | `String` | `std::string` |
| `byte[]`, `ReadOnlyMemory<byte>` | tag 5 | `Data` | `ByteArray` | `std::vector<uint8_t>` |
| `DateTimeOffset` | list `[utcTicksSinceUnixEpoch, offsetMinutes]` (100 ns ticks) | `ChannelDateTime` | `ChannelDateTime` | `dotnative::DateTime` |
| `TimeSpan` | tag 3, 100 ns ticks | `ChannelDuration` | `ChannelDuration` | `dotnative::Duration` |
| `Guid` | tag 4, lowercase `D` format | `UUID` | `java.util.UUID` | `std::string` |
| `Uri` | tag 4, `OriginalString` | `URL` | `java.net.URI` | `std::string` |
| `enum` (any integer underlying type) | tag 3, the underlying value | generated `enum` plus `.unknown(Int64)` | generated sealed interface plus `Unknown(raw)` | `enum class : int64_t` |
| `T?` (nullable value or reference type) | tag 0 or the value | `T?` | `T?` | `std::optional<T>` |
| `record`, `record struct` | map of member name to value | `struct` | `data class` | `struct` |
| `T[]`, `List<T>`, `IList<T>`, `IReadOnlyList<T>`, `IReadOnlyCollection<T>`, `IEnumerable<T>` | list | `[T]` | `List<T>` | `std::vector<T>` |
| `Dictionary`, `IDictionary`, `IReadOnlyDictionary` with `string` keys | map | `[String: V]` | `Map<String, V>` | `std::map<std::string, V>` |
| the same with an integer key type | map with invariant decimal string keys | `[K: V]` | `Map<K, V>` | `std::map<K, V>` |

Rules:

- **Unknown enum values are preserved.** C# keeps the numeric value in the enum; Swift and Kotlin carry `unknown(raw)`; C++ casts the integer. Echoing a value never loses it. An enum member named `Unknown` (or `Companion` in Kotlin) is renamed with a trailing `_` in Swift and Kotlin so it cannot clash with the fallback.
- **Records.** Decoders ignore unknown keys. A missing key decodes to `null` for a nullable member, to the declared default for a member with a default value, and is an error otherwise. Encoders write every member.
- **Optional parameters.** A default must be a literal, `null`, `default` or an enum member (`DNCH009`). The native protocol declares no default (Swift, Kotlin) or the same default (C++ synchronous virtuals); the generated glue substitutes the default when the argument is missing.
- **Decode failures.** On the native side a bad argument replies `invalid_argument`. In C# a bad value throws `NativeChannelException` with code `invalid_data`. The message starts with the value path, for example `echoScalars.value.u8: 300 is out of range for UInt8`.
- **Limits.** One message is at most 1 MiB, nesting is at most 16 levels and a list or map holds at most 4096 elements. Exceeding them fails the call with a `NativeChannelException`; the codec is unchanged from untyped channels. A native stream event that exceeds the limits terminates the stream with `invalid_event`.
- **Unsupported types** are `DNCH001` errors: `char`, `DateTime`, `object`, `dynamic`, tuples, classes and structs that are not records, generic records, multi-dimensional arrays, dictionary keys other than string or an integer type, `Task` or delegates inside a DTO, and `ref`/`out`/`in` parameters. A `Task`, `ValueTask` or `IAsyncEnumerable<T>` is only allowed as a method's direct return type.
- DTO simple names must be unique within the contract (and across contracts of one project): two different types with the same name are `DNCH001`. DTOs must be declared in the plugin project's own sources (see [limitations](#known-limitations)).

## Synchronous methods

A method returning `T` or `void` is synchronous. The generated native signature is synchronous too (`func deviceModel() throws -> String`, `fun deviceModel(): String`, `virtual std::string deviceModel()`), so the reply exists before the native handler returns. That makes the call deterministic and keeps it from deadlocking. A synchronous method cannot take a `CancellationToken` (`DNCH002`) and cannot be `[Background]` (`DNCH005`).

| Caller | In-process transport (release apps) | Remote preview (hot reload: C# on the development host, native on the device) |
| --- | --- | --- |
| UI thread | The request goes straight through `dotnative_send_plugin` on the calling thread, with no dispatcher hop. The native handler runs inline on the platform UI thread, so UIKit, AppKit and Android view APIs are legal. The reply queue is then pumped once and the reply is already there. The UI thread never blocks. If a hand-written handler did not reply inline, the call is cancelled and fails with `sync_not_completed`. | The request is sent as envelope 101 and the UI thread blocks until the socket reader thread delivers the reply (envelope 7). While it waits it services native-to-C# host calls for the session, but it does not run posted dispatcher work. Bounded by `PlatformChannels.SyncTimeout` (default 10 s): on expiry the call is cancelled and fails with `sync_timeout`, whose message says the call crossed the preview connection. |
| Background thread | The send is posted to the UI dispatcher and the calling thread blocks until the UI thread has run the handler and dispatched the reply. The UI thread is not blocked. Bounded by `SyncTimeout` (`sync_timeout`); disposing the session fails the call. | The same, with the reply signalled by the reader thread. |

Why sync calls are supported in preview, with a timeout, instead of being rejected: a contract that works in a release build has to keep working under hot reload, which is the main development loop. The price is a network round trip and a bounded wait. Holding a lock that the UI thread needs while making a synchronous call from a background thread ends in the timeout, not in a hang.

`SyncTimeout` is a property of the session's `PlatformChannels` (resolve `IPlatformChannels` from DI and cast), settable to any positive `TimeSpan` or `Timeout.InfiniteTimeSpan`. The first call on a contract also performs the [handshake](#versioning-and-the-handshake); a synchronous first call performs it synchronously.

A synchronous native handler may call a synchronous `[NativeCallback]` method inline (same thread, a plain nested call).

## Asynchronous methods and cancellation

`Task`, `Task<T>`, `ValueTask` and `ValueTask<T>` are asynchronous. The request is posted to the UI dispatcher, the native handler runs on the platform UI thread (unless `[Background]`) and the reply is polled on the UI thread.

One optional `CancellationToken` may be the last parameter (`DNCH004`); it is not sent as an argument. Cancelling it completes the C# task as cancelled immediately and sends kind 2 to native, which runs the native cancellation hook:

| Language | Hook |
| --- | --- |
| Swift | the implementation runs in a `Task`; cancellation cancels it (`try Task.checkCancellation()`, `Task.sleep`) |
| Kotlin | `NativeResult<T>.onCancel { ... }`; `isCancelled` |
| C++ | `dotnative::Completer<T>::OnCancel(fn)`; `IsCancelled()` |

A late reply for a cancelled call is ignored. Completions are thread-safe and the first one wins (`NativeResult` and `Completer` may be completed from any thread; the glue marshals the reply to the UI thread). A native handler that completes after cancellation does no harm.

A method without a token cannot be cancelled by the caller. A resource-producing operation needs more than dropping a late reply: FilePicker uses an operation-scoped `cancelPick` method and keeps receiving the original result, releasing a selected file if success races cancellation. Design such operations the same way.

## Streams

`IAsyncEnumerable<T>` as a direct return type declares a stream, only in `[NativeChannel]` interfaces (`DNCH013`). Each stream method owns an event channel `name#method` at the contract version, using the `EventChannel` protocol: `listen` (with the argument map), `next` and `cancel`. Events are envelopes `{"event": "data"|"end"|"error", ...}`.

- **Pull-based reads.** C# issues one `next` at a time. Nothing is transferred over the wire until it asks.
- **No producer flow control.** The native sink (`NativeStreamSink`, `StreamSink<T>`) is fire and forget and callable from any thread; there is no demand signal back to the producer. The native side buffers at most **64 events** per subscription. When a 65th event arrives while no read is pending, the buffer is **replaced** by a single `overflow` error event (`Native event buffer exceeded 64 events`), the producer is stopped and the stream ends with a `NativeChannelException` with code `overflow`. The events that were buffered and not yet read are dropped. Rate-limit producers that can burst. This behaviour is identical in the Swift, Kotlin and C++ SDKs and is covered by the `stream.fast-producer` scenario of the device suite.
- **One consumer per stream method and session.** A second concurrent `await foreach` fails with `busy`. After the first finishes the slot is free again.
- **Cancellation.** Disposing the enumerator (leaving `await foreach`, `break`, or cancelling the token) sends `cancel` and runs the native cancellation closure (`NativeStreamCancellation` in Swift, `NativeCancellable` in Kotlin, a `std::function<void()>` in C++). In Swift and Kotlin it runs at most once: on unsubscribe, on session reset or when the producer terminates. In C++ it runs on unsubscribe or reset, not when the producer ends.
- **Errors.** `sink.failure(error)` (Swift/Kotlin) or `Failure(...)` (C++) terminates the stream; C# receives the mapped `NativeChannelException`, typed if the code is declared. Throwing from `listen` has the same effect. `endOfStream()` completes it normally.
- Native `listen` and cancel run on the UI thread; sinks may be fed from any thread.

## Native-to-C# callbacks

An interface marked `[NativeCallback]` is implemented in C# and called from native code. The generator emits `<Name>Callback.Register(IPlatformChannels, impl)` in C# (one handler per contract and session; a duplicate throws `InvalidOperationException`; disposing the result unregisters) and a host proxy in each language: `enum BatteryHost` (Swift), `object BatteryHost` (Kotlin), `namespace BatteryHost` (C++; call `BatteryHost::Register(registrar)` once from the plugin entry on the UI thread).

| C# method | Native proxy | How it is called |
| --- | --- | --- |
| `T M(...)` / `void M(...)` (default, `[MainThread]`) | synchronous (`try BatteryHost.lowThreshold()`) | `dotnative_host_invoke` on the calling thread. In release the C# handler runs inline on that thread. The proxy requires the platform UI thread and otherwise throws `wrong_thread`; there is no implicit blocking hop. |
| the same with `[Background]` | synchronous | callable from any native thread; the C# handler runs on that thread and must be thread-safe |
| `Task` / `Task<T>` / `ValueTask<T>` | Swift `async throws`; Kotlin `(callback: (Result<T>) -> Unit) -> NativeCancellable`; C++ `(callback) -> std::function<void()>` | posted with `dotnative_host_post`; C# runs the handler on the UI dispatcher (thread pool for `[Background]`) and answers with a kind 4 packet. The Kotlin callback runs on the main looper, the C++ callback on the UI thread. Cancelling (a cancelled Swift task, the returned Kotlin or C++ cancel handle) posts kind 2 and cancels the handler's `CancellationToken`. |

Every request carries the contract hash; C# rejects a mismatch with `contract_mismatch`. A C# exception in a handler becomes an error reply: `NativeChannelException` keeps its code, message and details; `OperationCanceledException` is a cancelled reply; anything else is code `exception` with the exception message and its type name as details. An unknown method replies `not_implemented`; no registered handler replies `missing_callback`; calling an asynchronous callback method through the synchronous path replies `sync_unsupported`. A reply that cannot be encoded replies `invalid_reply`.

In remote preview, async host calls travel as envelope 10 (device to host) and are answered as envelope 101 carrying kind 4. A synchronous host call without an in-process host sends envelope 11 and blocks the calling native thread until envelope 103 arrives or 10 s pass (status 3, surfaced natively as `sync_timeout`). The host executes the call on the managed UI thread: inline when that thread is blocked in a synchronous call, otherwise posted to the dispatcher (`[Background]` methods run on a pool thread instead).

### Callback lifetime and shutdown

Keep the registration for as long as its handler can use the screen or service it references. For example, a screen can hold the result of `NativeCallbacks.Register(channels, handler)` and call `registration.Dispose()` when it closes. Disposing the same registration twice leaves any replacement handler in place. Session shutdown also releases the registration's references to the handler and channels.

During shutdown, the managed host answers queued synchronous preview calls with `disposed` and their original call IDs, even if the UI loop has stopped. Delivery still requires a connected peer. Pending C# method calls fail with `ObjectDisposedException`. An asynchronous callback already running should observe its cancellation token and release resources in `finally`. Shutdown requests cancellation without waiting for arbitrary callback code to finish.

Custom hosts should handle errors from `ApplicationSession.Dispose()` or `DisposeAsync()`. A throwing cancellation callback or transport detach is reported after the session attempts the remaining cleanup. Avoid relying on the UI loop to process more work during teardown.

## Threading

An Android application with [its own thread](android-app-thread.md) runs C# there.
Native handlers still run on the main looper, and a synchronous `[NativeCallback]` from the main looper runs on the
application's thread. The calling thread waits and meanwhile serves calls in the other direction.

| Method | Default | `[Background]` |
| --- | --- | --- |
| C# to native, async | native handler on the platform UI thread (iOS and macOS main thread, Android main looper, GTK or WinUI UI thread); `[MainThread]` states it explicitly | the glue hops to a background executor (Swift detached task, an SDK worker thread in Kotlin, a detached worker thread in C++) and marshals the reply back to the UI thread |
| C# to native, sync | platform UI thread, inline for UI-thread callers | not allowed (`DNCH005`) |
| Stream producer | `listen` and cancel on the UI thread; sinks callable from any thread | the same |
| Native to C#, async | C# handler on the UI dispatcher | thread pool |
| Native to C#, sync | must be called on the platform UI thread, runs inline | any thread, runs inline on the caller |

`[MainThread]` and `[Background]` apply to a method or to the whole interface; a method attribute wins. Both on one target is `DNCH006`. In Swift a `[Background]` method is declared `nonisolated` in the otherwise `@MainActor` protocol.

Native input callbacks establish DotNative's `DispatcherSynchronizationContext`, so an `await` inside a button handler resumes on the UI dispatcher. `ConfigureAwait(false)` or `Task.Run` leaves it; post state changes back explicitly.

## Errors

C# clients throw only `NativeChannelException` (a `PluginException` with `Code`, `Message` and `Details`), `OperationCanceledException` and `ObjectDisposedException` for native failures.

A typed error is declared with a `partial` class deriving from `NativeChannelException` (top-level, not generic) and `[NativeError("code")]`; the generator adds `ErrorCode` and constructors. `[NativeThrows(typeof(MyError))]` on an interface or method lists what it may throw; the generated client maps those codes to the typed exception. Other codes stay a plain `NativeChannelException` with the native code. Natives get a throwable type per declared error (see [Naming](#naming)); throw it from an implementation to reply with that code.

Codes produced by the runtime (not by plugin code):

| Code | Raised by | Meaning |
| --- | --- | --- |
| `invalid_data` | C# | a native reply or event does not match the contract type; the message starts with the value path |
| `invalid_argument` | native glue, and C# for host requests | a request argument does not match the contract type, or a host request is malformed |
| `contract_mismatch` | C# (`NativeContractMismatchException`), and C# for host calls | the C# and native sides were generated from different contracts |
| `missing_plugin` | Rust core | no native handler is registered for the channel (on the contract's meta channel it means a hand-written native side, see below) |
| `not_implemented` | native SDKs, and C# for host calls | unknown method |
| `native_error` | native glue | an implementation threw something that is not a declared error; the message is the description of the error |
| `exception` | C# | a `[NativeCallback]` handler threw an exception that is not a `NativeChannelException`; details carry the exception type name |
| `missing_callback` | C# | no handler is registered for the callback contract |
| `wrong_thread` | native host proxy | a `[MainThread]` callback was called from a non-UI thread |
| `sync_timeout` | C# sync call, handshake, native sync host call | the reply did not arrive within `SyncTimeout` (`SyncTimeout`, 10 s by default; a native synchronous host call in preview waits a fixed 10 s) |
| `sync_not_completed` | C# | an in-process native handler of a synchronous method returned without replying |
| `sync_unsupported` | C# | an asynchronous callback method was invoked through the synchronous host path |
| `busy` | C#, Rust core, native event SDKs | 256 calls are already pending, the plugin reply queue is full, or a stream already has a consumer |
| `unavailable` | C# | the host has no plugin transport |
| `overflow`, `invalid_event`, `stream_error`, `not_listening` | event SDKs | a stream buffer overflow, an event that exceeds the codec limits, a failed `listen` and a read without subscription |
| `missing_host`, `session_reset`, `host_queue_full`, `host_post_failed`, `invalid_request`, `invalid_reply` | native host proxies | no C# host registered, the native session was reset during a call, the 256-entry host queue is full, the host rejected a call, the arguments exceed the codec limits, or the reply is malformed |

## Versioning and the handshake

Each contract has a **version** (`Version = N`, part of the channel ID) and a **hash**: the first 16 lower-case hex characters of the SHA-256 of a canonical contract text. The hash covers wire names, types, defaults, method kinds, threading, declared error codes and the generator version. The canonical text of the reference contract is a snapshot in `tests/DotNative.Contracts.Tests/Snapshots/ReferenceContract.canonical.txt`.

Generated native glue registers a meta channel `name#contract` whose `describe` method replies `{version, hash, generator}`. The C# client calls it once per session and contract, before the first call:

- equal: proceed;
- different: `NativeContractMismatchException` (`contract_mismatch`), for example `acme.battery: C# contract is v1 (hash 5f2d5248e53d0325), native implementation is v1 (hash 89bc444ce5abe720). Run 'dotnative plugin generate' and rebuild the native plugin.`;
- `missing_plugin` or `not_implemented`: a hand-written native side without the meta channel; the call proceeds unverified;
- no answer within `SyncTimeout`: `sync_timeout`.

A mismatch is cached for the session. Transport failures are not cached. In preview the handshake is an extra round trip. Native-to-C# calls carry the hash in every request and are rejected by C# on mismatch.

**When to bump `Version`.** The version is part of the channel ID (`name/vN`), the hash is not. A hash change alone (any edit to the contract) already makes the handshake refuse an out-of-date native build with `contract_mismatch`, so a bump is not needed to detect staleness. Bump the version when old native implementations can still exist next to the new C# and you want a distinct channel: calls for `vN+1` then never reach a handler of an older native build. The handshake channel `name#contract` does not depend on the version, so an out-of-date native build still answers `describe` and the mismatch is reported with both versions. All native implementations must be regenerated and rebuilt for the new version. To keep wire compatibility with an existing hand-written protocol, preserve the method names and the argument and result shapes (FilePicker did this).

### Staleness check

`dotnative/contracts.lock` records the hash of each contract. At build time the generator compares the contracts in the compilation with the lock. When a contract is new, changed or the lock is missing, or the lock was written by another generator version, the build fails with `DNCH100`:

```text
error DNCH100: Native contract files are stale: acme.battery v1 is 5f2d5248e53d0325 but dotnative/contracts.lock has 89bc444ce5abe720. Run 'dotnative plugin generate'.
```

`dotnative plugin generate --check` regenerates in memory, compares every generated file and the lock byte for byte and exits non-zero with a summary (use it in CI); it also reports obsolete files and, for the lock, which contract hash changed. The build check compares contract hashes only; a hand-edited `Contracts.g.*` is caught by `--check`, not by the build. A project that has no native sources can opt out with `<DotNativeContractNatives>false</DotNativeContractNatives>`. The check is active in a project that declares at least one contract; consumers of a package are not affected.

## Diagnostics

All are errors in category `DotNative.Contracts`. `dotnative plugin generate` prints the same messages in compiler format (`file(line,column): error DNCHnnn: ...`) and writes nothing when any is reported.

| ID | Meaning |
| --- | --- |
| `DNCH001` | Unsupported type (also a `ref`/`out`/`in` parameter, an unresolved type, or two different DTOs with the same simple name) |
| `DNCH002` | Synchronous method with a `CancellationToken` |
| `DNCH003` | Duplicate wire method name (includes overloads) |
| `DNCH004` | `CancellationToken` not the last parameter, or repeated |
| `DNCH005` | `[Background]` on a synchronous channel method |
| `DNCH006` | Both `[MainThread]` and `[Background]` on one target |
| `DNCH007` | Invalid channel name (letters, digits, `.`, `-`, `_`) or version (positive integer) |
| `DNCH008` | Invalid interface: generic, inherits another interface, has a property or event, a generic method, or is both `[NativeChannel]` and `[NativeCallback]` |
| `DNCH009` | Unsupported default value (use a literal, `null`, `default` or an enum member) |
| `DNCH010` | Duplicate wire member or parameter name (rename one with `[NativeName]`) |
| `DNCH011` | Invalid `[NativeError]`: not a partial top-level non-generic class deriving from `NativeChannelException`, invalid code, or the same code declared twice |
| `DNCH012` | `[NativeThrows]` type without `[NativeError]` |
| `DNCH013` | Invalid stream: not returned directly, wrapped in a task, or declared in a `[NativeCallback]` interface |
| `DNCH014` | Reserved or empty wire name |
| `DNCH015` | Two contracts with the same name and version in one compilation |
| `DNCH016` | A record contains itself by value, directly or through a cycle of records (`Node(string Name, Node? Next)`). Swift and C++ cannot declare such a struct; the message names the cycle path. Use a list or dictionary member to refer back |
| `DNCH100` | Native contract files are stale or missing |

## Untyped channels

The layer below typed contracts. Use it for a quick handler, for a protocol that is already deployed, or when a payload does not fit the typed codec.

The app registers the package's public service through ordinary .NET DI. The plugin obtains a `MethodChannel` with a readable name, such as `channels.Get("dotnative.file-picker")`. Swift and Kotlin use `NativeChannels.channel("dotnative.file-picker")`; C++ uses `registrar.Channel("dotnative.file-picker")`. Use the same name and version on every side; version defaults to 1. The SDK derives the transport ID internally from SHA-256 of UTF-8 `name/vN`. No csproj channel declaration or generated channel files are needed.

For native event streams use `EventChannel` on the C# side and `NativeEventChannel` (Swift, Kotlin) or `DotNativeEvents.hpp` (C++) on the native side; see [plugin authoring](plugin-authoring.md#untyped-event-streams).

### Wire format

All integer fields are little-endian. Requests contain an eight-byte positive call ID, four-byte channel ID, four-byte operation kind, and encoded payload.

| Kind | Meaning |
| --- | --- |
| 1 | Invoke a method; the payload is a map `{"method", "arguments"}`. Typed clients always send `arguments` as a map, empty when there are no parameters. |
| 2 | Cancel the call with this ID. |
| 3 | Internal: reset the native session. Registrations survive on Apple platforms while resources are released. Android detaches registrations when its Activity session ends. |
| 4 | C# reply to an asynchronous native-to-C# call, delivered to the handler of that channel: `[call id u64][channel u32][4][status u32][value]`. Native-to-C# call IDs are allocated by the native SDK; the core keeps no bookkeeping for them. |

Replies contain the call ID, four-byte status and encoded value. Status 0 succeeds, 1 returns an error map (`code`, `message`, optional `details`), and 2 cancels. Each call has one terminal result; late replies are ignored. At most 256 calls are pending. Rust bounds its reply queue and converts pressure into a `busy` error rather than waiting forever. A kind 1 request for an unregistered channel is answered `missing_plugin`.

The codec supports null, booleans, signed Int64, double, strict UTF-8 strings, byte arrays, string-keyed maps and lists. Tags are 0=null, 1=false, 2=true, 3=integer, 4=string, 5=bytes, 6=map, 7=list, 8=double. Strings/bytes and collections carry four-byte lengths. Maps encode key/value pairs. Maximum payload is 1 MiB, nesting is limited to 16, collections to 4096 elements. JSON and reflection are not part of the runtime protocol. The typed layer adds no codec change; tag 8 means managed and native runtimes of a plugin must ship together.

#### Native-to-C# host calls

Added for `[NativeCallback]`; additive to the C ABI in `native/core/src/plugins.rs`. Request: `[call id u64 != 0][channel u32][kind u32][payload]`, payload a map `{"method", "arguments", "hash"}`; reply `[call id u64][status u32][value]`.

| Function | Use |
| --- | --- |
| `int32_t dotnative_host_post(const uint8_t *request, size_t length)` | Asynchronous call (kind 1) or cancel (kind 2), from any thread. Returns 0 queued, -1 invalid, 2 queue full (256 entries or 16 MiB). |
| `size_t dotnative_poll_host(uint8_t *buffer, size_t capacity)` | C# polls queued requests on the UI thread; same contract as `dotnative_poll_plugin` (an insufficient buffer returns the required length without consuming the request). |
| `int32_t dotnative_register_host(handler)` | C# registers the handler of synchronous host calls once; null clears it. |
| `int32_t dotnative_host_invoke(request, length, reply, context)` | Synchronous call on the calling thread (kind 1 only). Returns 0 when `reply` was invoked exactly once before returning, 1 when there is no host, 3 when a preview round trip timed out, -1 when the request is invalid. |

The answer to an asynchronous call is a kind 4 packet sent with `dotnative_send_plugin`. Android reaches the same functions through the one JNI bridge (`NativeChannels.nativeHostPost` and `nativeHostInvoke`).

#### Preview envelopes

The remote preview carries plugin traffic over the existing development connection:

| Envelope | Direction | Content |
| --- | --- | --- |
| 101 | host to device | plugin request, including kind 4 answers to async host calls |
| 7 | device to host | plugin reply (delivered to `PlatformChannels.AcceptReply` on the reader thread) |
| 10 | device to host | asynchronous host call |
| 11 | device to host | synchronous host call; the device thread blocks |
| 103 | host to device | reply to a synchronous host call |

### Thread and memory ownership

C# queues calls through its UI dispatcher. Native dispatch borrows bytes for the duration of the C ABI callback. Swift/Kotlin copy those bytes before asynchronous work. Native replies are copied into Rust's queue and polled on the C# UI thread. Native handles never become managed pointers.

Native input callbacks establish DotNative's `DispatcherSynchronizationContext`. Therefore an ordinary `await` inside a button/input callback resumes on the app's UI dispatcher. `ConfigureAwait(false)` or `Task.Run` deliberately leaves that context; explicitly post state changes back in those cases. Release uses the OS UI thread; remote preview uses the managed host's dedicated UI thread.

A resource-producing operation needs more than dropping a late reply. FilePicker uses an operation-scoped `cancelPick` method and continues receiving the original result, releasing a selected file if success races cancellation. Native resources are also released on session reset/disconnect. Reads keep their response even if cancellation arrives in flight, preserving stream position.

### Release and development

Release uses generated `LibraryImport` calls into a small C ABI: send, poll, register, reply and reset, plus the host-call functions above. Native implementations register one callback per channel. Android has one generic JNI bridge; plugin methods need no individual JNI exports.

Remote preview carries requests in envelope 101 and replies in envelope 7 over the existing development connection. The native device presents the dialog and reads files. Direct native imports remain local/release-only. No file is implicitly copied to disk on the development host.

DotNative.App ships a C# native build tool. Plugin `buildTransitive` targets contribute source paths and registration entries; the build compiles Swift into link inputs or stages Kotlin for Gradle. The repository CLI performs the equivalent preview build from project references. Its NuGet dependency discovery is not yet generalized.

The first implementation is `plugins/DotNative.FilePicker`, now declared as a typed contract. `plugins/DotNative.ContractSample` exercises every feature of the typed layer.

## iOS notifications and APNs registration

The Apple plugin SDK owns one `UNUserNotificationCenterDelegate` multiplexer.
Register a plugin delegate with `NativeNotifications.register("vendor.plugin", delegate: handler)`;
remove it with `unregister`. Registration by ID replaces only that plugin. Plugins
must not assign `UNUserNotificationCenter.current().delegate` themselves. The
multiplexer preserves a delegate that the app installed before registration.
It cannot prevent an unrelated SDK from replacing the global delegate afterwards.

Callbacks are forwarded on the main actor. Foreground presentation options are
unioned; the OS completion is called once after all subscribers reply, or after a
five-second deadline. Duplicate/late replies do not finish the OS callback again.
Plugins must filter their notifications (for example, remote push versus their
own local notification identifiers). A Firebase subscriber must not treat local
notification taps as remote messages. Delegate registrations are process-scoped,
so callbacks remain available while the app is backgrounded.

The iOS runner forwards APNs registration success/failure through
`dotnative_apns_registered` / `dotnative_apns_failed`. Subscribe using
`NativeNotifications.observeAPNs(id, registered:failed:)`; remove using
`removeAPNsObserver`. Late subscribers receive the last device token. Plugins do
not need to swizzle AppDelegate registration methods. This API covers token
registration, not background-fetch/silent-push processing.

Existing custom iOS runners must add these forwarding methods from the current
runner template before using plugins migrated to this API. Rebuild the runtime
and plugins together; this is not compatible with an older Apple plugin SDK.

## Known limitations

Each item was checked against the generator, the SDK sources or a test in this repository.

- **Swift `URL` rejects empty strings.** `Uri` maps to `URL`, and `URL(string: "")` is `nil`, so a native decode of an empty URI fails with `invalid_argument`. C# accepts it. Avoid empty `Uri` values; use `string` when an empty value is meaningful.
- **Swift `Decimal` normalises the scale.** `decimal` travels as text; Swift parses `1.50` and writes back `1.5`. Numeric value is preserved, trailing zeros are not. Kotlin (`BigDecimal`) and C++ (opaque `std::string`) keep the text they received.
- **`List<byte>` is unsupported for C++.** The C++ codec maps `std::vector<uint8_t>` to the byte-string wire type, which differs from a C# list of integers, so a `List<byte>` (or `IList<byte>` and so on) is a generation error when `Platform/Windows` or `Platform/Linux` exists. Use `byte[]` or `ReadOnlyMemory<byte>`. Swift and Kotlin accept it.
- **DTOs must live in the plugin project's sources.** `dotnative plugin generate` analyses the project's `*.cs` files (not `bin/`, `obj/`, hidden directories or nested projects) plus single-file `<Compile Include="...">` links in its `.csproj`. A DTO from a referenced assembly or a glob link is not seen.
- **DTO simple names are unique.** Wire type names are the simple C# names; two types with the same name in different namespaces are `DNCH001`.
- **A record cannot contain itself by value.** A nullable or plain member that leads back to the record, directly or through other records, is `DNCH016` in the build and in `plugin generate`. Referring to itself through a list or array (`Tree.Children`) is supported in all languages; C++ additionally rejects a dictionary value that leads back to its own record.
- **Streams have no producer flow control.** See [Streams](#streams): bursts of more than 64 unread events end the stream with `overflow`.
- **Preview limits.** A synchronous call from the UI thread blocks it for the round trip, and `[MainThread]` callbacks block the device's UI thread while C# runs. Native source edits require restarting the CLI session.
- **MSVC is not compile-verified.** The C++ SDK header and the generated headers are type-checked with Apple clang and (syntax only) mingw-w64 GCC, including `windows.h`; there is no MSVC run. The C++ implementation is exercised by a host test (`cpp-contract-test.cpp`) on macOS and Linux, not on a Windows device.
- **Device evidence.** The recorded device suite (`tests/native/contracts/results/`) covers macOS, the iOS simulator and the Android emulator, in release and preview mode (Android: release 31 of 31 scenarios; preview 29 passed, 2 release-only scenarios skipped). Linux and Windows are type-checked and host-tested only.
- **Scaffold.** `dotnative plugin new` creates an untyped plugin (see the top of this page).
