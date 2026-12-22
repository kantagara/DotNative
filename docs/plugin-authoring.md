# Native and .NET service plugins

The DotNative CLI creates service plugins for Android, iOS, macOS, Windows and
Linux. Native implementations run in the native renderer. C# implementations are
platform-targeted .NET libraries, statically compiled with the bindings host.
Neither path needs MAUI or reflection-based plugin discovery.

Native plugins talk to C# over [plugin channels](plugin-channels.md). The
recommended way to define one is a typed contract: write a C# interface, run
`dotnative plugin generate`, implement the generated protocol in Swift, Kotlin
and C++. See [Write a typed channel](#write-a-typed-channel).

See [mobile permissions and native dependencies](plugin-permissions.md) for build-time declarations in C#.

## Connect a plugin to an app

### Install from NuGet

Use standard NuGet tooling with a feed containing a framework-compatible
package. For example, set `$version` to the Camera version in that feed.

```sh
dotnet package add DotNative.Camera --version "$version"
```

NuGet adds the package reference. Register the service in your existing
startup code, or call an extension method that performs the registration.

```csharp
using DotNative.Camera;

// After creating the application builder
builder.Services.AddCamera();
```

The DotNative CLI discovers native assets and permission requirements from
the restored package during mobile builds. No second install command is
needed. For iOS, supply the camera purpose in a compiled application file.
Check the declarations with `dotnative plugin plan --project . --platform ios`
using a CLI that supports this command. NuGet restore alone does not check
for missing purposes or conflicting plugin hosts. The build reports
conflicting hosts as `DNPLUGIN003`.

### Let the CLI register the service

From a template app with a sibling `Trail.Device` plugin, run

```sh
dotnative plugin add ../Trail.Device
```

The command adds the reference, imports native targets and registers
`AddTrailDevice()` on the builder's services. It restores the project and
rolls back both files if restore fails. Repeating the command is safe.

For a published package, use `Package.Id@version`. Configure a feed containing
the matching framework release first. Review the plugin and its build targets
before adding it. For example, set `$version` to the version from your feed.

~~~sh
dotnative plugin add "DotNative.FilePicker@$version"
~~~

The CLI restores a candidate graph in a temporary directory and reads the
package's compile-time assembly metadata. It looks for a single public
`Add…(this IServiceCollection services)` extension. The method and namespace
can differ from the package ID. If several methods qualify, choose one with
`--registration DotNative.FilePicker.AddFilePicker`. The CLI expects one
application builder declaration in a top-level C# file.

`DNPLUGIN003` means the graph includes the standalone `DotNative.Plugins.Core`
SDK. Use the package built for the DotNative framework or reference its
framework project by path. A registration override cannot resolve duplicate
framework types. The CLI rejects this graph before editing your files.

Beginning with the release after rc.5, the build targets in the DotNative package
report the same `DNPLUGIN003` error when you use `dotnet package add` or edit
the project yourself. NuGet has already added the reference in that case. Find
the package that brings in the standalone SDK and select a version that depends
on DotNative.

~~~sh
dotnet nuget why FirstApp.csproj DotNative.Plugins.Core
~~~

With rc.5 the same mix fails in `AppEntry.cs` with CS0433 for `IUiDispatcher`.
Permissions and SecureStorage 0.1.0-preview.18 use the standalone SDK under the
same package IDs. Use 0.1.0-preview.19 or later with the framework.

The generated app now calls `builder.Services.AddFilePicker()`. Running the
command again leaves the project and startup source unchanged. The independent
Plugins SDK preview uses different host channels. Keep its packages in a
separate feed when testing a framework release.

## Required C# service shape

Use one implementation class per plugin. Keep platform checks and native calls
together in `{Name}Service`. Add a second implementation only when it provides
different behavior, such as opening a browser on desktop.

Organize the file in this order and skip the parts your plugin doesn't need.

1. **Configuration.** Register SDK credentials once. Keep startup flags in a
   separate options record and default them to `false`.
2. **Public API.** Define one interface per product. For example, keep
   `InitializeAsync` on `I{Name}App` and event tracking on its own interface.
3. **Registration.** In `Add{Name}`, register the service with `TryAddSingleton`
   and map every product interface to the same instance.
4. **Implementation.** Validate arguments on every platform. If the SDK is
   unavailable, return the documented empty result without calling native code.
5. **Startup.** If the plugin starts with the app, register one
   `IApplicationInitializer` to call the product interfaces. The app only
   needs to call `Add{Name}`.

For example, a battery plugin can read `BatteryOptions` in its initializer.
The app can opt into monitoring when it registers the options.

```csharp
builder.Services.AddSingleton(new BatteryOptions(MonitorOnStartup: true));

public sealed record BatteryOptions(bool MonitorOnStartup = false);
```

For a typed channel, inject the generated client interface (such as
`IBatteryApi`) directly into the service. For an untyped channel, inject
`IPlatformChannels`, keep the channel name in a constant, and route calls
through one private `InvokeAsync` method. The service can also take a
presentation target and an optional configuration factory.

`net10.0` exposes each product as an `IServiceProvider` property. Resolve with
`GetRequiredService<T>()` at the call.

## Create a native plugin

Install the [DotNative CLI](../tools/DotNative.Cli/README.md), then run from your workspace:

```sh
dotnative plugin new --name Acme.Device --output ../Acme.Device
```

The generated project contains a PascalCase C# service and DI extension, Kotlin
under `Platform/Android`, Swift under `Platform/iOS` and `Platform/Mac`, and C++17
under `Platform/Windows` and `Platform/Linux`. Reference its csproj from your app
and register it with `builder.Services.AddAcmeDevice()`.

The scaffold is an **untyped** channel plugin: `NativeService` calls
`channels.Get("dotnative.plugins.acme-device").InvokeAsync("read", ...)` and each
platform registers one hand-written `read` handler. It contains no contract and
no generated native files, and `dotnative plugin new` does not write
`dotnative/plugin.json`. To make a plugin typed, follow the next section in the
scaffolded project (replace the scaffolded handlers and `NativeService`), or
start from any project that references DotNative.

`Build()` returns `DotNativeApplication`, which owns startup and shutdown.
Register services through `builder.Services.Add...(...)`; configuration is passed
as parameters to the registration method. Components created through DI can
receive individual service interfaces through constructor injection.

## Write a typed channel

This walk-through builds `Acme.Battery`: one synchronous method, one asynchronous
cancellable method, one stream, one native-to-C# callback and one typed error.
Every snippet below was compiled or type-checked against the generated output
(see [what was verified](#what-the-snippets-were-checked-with)). The API
reference for everything used here is [plugin channels](plugin-channels.md).

Create the plugin (`dotnative plugin new --name Acme.Battery --output ../Acme.Battery`,
entry name `AcmeBatteryPlugin`; delete the scaffolded `NativeService.cs` and
`Registration.cs`, whose `AddAcmeBattery` this tutorial replaces) and make sure its
project references `DotNative` (a `PackageReference`, or the source `ProjectReference`
the scaffold writes). The
`DotNative` package carries the contract generator as an analyzer; there is nothing
else to install. A project inside this repository imports
`../../eng/DotNative.Contracts.targets` instead, as `plugins/DotNative.FilePicker` does.

### 1. Write the contract

Add `BatteryContract.cs`. `dotnative plugin generate` applies the SDK implicit usings when
`ImplicitUsings` is enabled (in the `.csproj` or a `Directory.Build.props`), so the
usings below are optional there; they keep the file self-contained.

```csharp
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DotNative.Plugins;

namespace Acme.Battery;

public enum ChargeState
{
    Discharging = 0,
    Charging = 1,
    Full = 2,
}

public sealed record BatteryStatus(double Level, ChargeState State, bool IsLow);

[NativeError("battery.unavailable")]
public sealed partial class BatteryUnavailableException : NativeChannelException;

[NativeChannel("acme.battery", Version = 1)]
[NativeThrows(typeof(BatteryUnavailableException))]
public interface IBatteryApi
{
    string DeviceModel();

    Task<BatteryStatus> MeasureAsync(int samples, CancellationToken cancellationToken = default);

    IAsyncEnumerable<BatteryStatus> WatchAsync(CancellationToken cancellationToken = default);
}

[NativeCallback("acme.battery.host", Version = 1)]
public interface IBatteryHost
{
    double LowThreshold();
}
```

- `DeviceModel()` is synchronous: the native implementation answers before it returns.
- `MeasureAsync` is asynchronous. The token is not sent as an argument; cancelling
  it cancels the call on the native side.
- `WatchAsync` returns `IAsyncEnumerable<T>`, so it is a stream.
- `IBatteryHost` is implemented in C# and called by native code.
- `BatteryUnavailableException` is a typed error. `[NativeThrows]` on the interface
  declares that any method may throw it.
- `ChargeState` avoids a member named `Unknown` so the native names stay plain: Swift and
  Kotlin rename such a member (`unknown_`, `Unknown_`) because the generated fallback case
  for unrecognised values uses the name.

Add `dotnative/plugin.json` with a Kotlin package for the generated file. Without
`kotlinPackage` the generator uses the package of an existing `.kt` file in
`Platform/Android`, and the scaffolded handlers use `com.dotnative.plugins`, the
SDK's own package.

```json
{
  "id": "Acme.Battery",
  "kind": "native",
  "entry": "AcmeBatteryPlugin",
  "kotlinPackage": "com.acme.battery"
}
```

The C# half (client, DI registration, callback dispatcher, codecs and the error
constructors) is generated by the compiler on every build. Until the native files
exist the build fails with `DNCH100`.

### 2. Generate the native files

```sh
dotnative plugin generate --project ./Acme.Battery
```

```text
  wrote Platform/Android/Acme.Battery.Contracts.g.kt
  wrote Platform/Linux/Acme.Battery.Contracts.g.hpp
  wrote Platform/Mac/Acme.Battery.Contracts.g.swift
  wrote Platform/Windows/Acme.Battery.Contracts.g.hpp
  wrote Platform/iOS/Acme.Battery.Contracts.g.swift
  wrote dotnative/contracts.lock
  acme.battery v1 89bc444ce5abe720
  acme.battery.host v1 ea0f35ced70d87d7
Generated 2 contract(s); 6 file(s) written, 0 unchanged.
```

Inside a DotNative checkout use
`dotnet run --project tools/DotNative.Cli -- plugin generate --project <dir>`.
`--project` takes the plugin directory or its `.csproj` (default: the current
directory). Files are written only for the `Platform/*` directories that exist.
Commit the `<Plugin>.Contracts.g.*` files and `dotnative/contracts.lock`; they are part of
the plugin's sources and the package. The lock looks like this:

```text
# dotnative contracts lock v1 (generated by 'dotnative plugin generate')
generator 1
contract acme.battery v1 89bc444ce5abe720
contract acme.battery.host v1 ea0f35ced70d87d7
file Platform/Android/Acme.Battery.Contracts.g.kt sha256:...
...
```

The generated Swift protocol, Kotlin interface and C++ class that you implement
are, in the order of the contract:

```swift
@MainActor protocol BatteryApi: AnyObject {
  func deviceModel() throws -> String
  func measure(samples: Int32) async throws -> BatteryStatus
  func watch(sink: NativeStreamSink<BatteryStatus>) throws -> NativeStreamCancellation
}
enum BatteryApiChannel { @MainActor static func register(_ implementation: BatteryApi) }
enum BatteryHost { static func lowThreshold() throws -> Double }   // calls C#
struct BatteryUnavailableError: NativeChannelError { init(_ message: String, details: PluginValue = .null) }
```

```kotlin
interface BatteryApi {
    fun deviceModel(): String
    fun measure(samples: Int, result: NativeResult<BatteryStatus>)
    fun watch(sink: NativeStreamSink<BatteryStatus>): NativeCancellable
}
object BatteryApiChannel { fun register(implementation: BatteryApi) }
object BatteryHost { fun lowThreshold(): Double }                  // calls C#
class BatteryUnavailableException(message: String, details: Any? = null) : NativeChannelException(...)
```

```cpp
class BatteryApi {
public:
  virtual std::string deviceModel() = 0;
  virtual void measure(int32_t samples, dotnative::Completer<BatteryStatus> result) = 0;
  virtual std::function<void()> watch(dotnative::StreamSink<BatteryStatus> sink) = 0;
};
inline void RegisterBatteryApi(const dotnative::PluginRegistrar &registrar, std::shared_ptr<BatteryApi> implementation);
namespace BatteryHost { inline void Register(const dotnative::PluginRegistrar &registrar); inline double lowThreshold(); }
```

The Swift protocol is `@MainActor`, so the implementation runs on the main thread;
an asynchronous method becomes `async throws` (cancel it with the Swift `Task`),
and a stream becomes a method that receives a sink and returns the cancellation.
Kotlin and C++ asynchronous methods receive a completer (`NativeResult`,
`dotnative::Completer`) that may be completed from any thread and has an
`onCancel` / `OnCancel` hook.

### 3. Implement it natively

Replace the scaffolded handlers with one implementation per language. The plugin
entry (`AcmeBatteryPlugin`) must keep the form the build calls: `Name.register()` on
the main actor for Swift, `Name(activity)` in package `com.dotnative.plugins` for
Kotlin, and `void Name(const dotnative::PluginRegistrar&)` for C++.

**Swift** (`Platform/iOS/AcmeBatteryPlugin.swift`; `Platform/Mac` takes the same
file, whose `#else` branches report the battery as unavailable on macOS):

```swift
import Foundation
#if canImport(UIKit)
import UIKit
#endif

@MainActor private final class BatteryImpl: BatteryApi {
  func deviceModel() throws -> String {
    #if canImport(UIKit)
    return UIDevice.current.model
    #else
    return "Mac"
    #endif
  }

  func measure(samples: Int32) async throws -> BatteryStatus {
    let count = max(samples, 1)
    var total = 0.0
    for _ in 0..<count {
      try Task.checkCancellation()  // the Task is cancelled when C# cancels the token
      total += try readLevel()
      try await Task.sleep(nanoseconds: 100_000_000)
    }
    return try status(level: total / Double(count))
  }

  func watch(sink: NativeStreamSink<BatteryStatus>) throws -> NativeStreamCancellation {
    #if canImport(UIKit)
    UIDevice.current.isBatteryMonitoringEnabled = true
    let emit = { [unowned self] in
      if let level = try? self.readLevel(), let value = try? self.status(level: level) {
        sink.success(value)
      }
    }
    emit()
    let observer = NotificationCenter.default.addObserver(
      forName: UIDevice.batteryLevelDidChangeNotification, object: nil, queue: .main
    ) { _ in MainActor.assumeIsolated { emit() } }
    return NativeStreamCancellation {
      NotificationCenter.default.removeObserver(observer)
      UIDevice.current.isBatteryMonitoringEnabled = false
    }
    #else
    throw BatteryUnavailableError("Battery monitoring is not implemented on macOS.")
    #endif
  }

  private func readLevel() throws -> Double {
    #if canImport(UIKit)
    UIDevice.current.isBatteryMonitoringEnabled = true
    let level = UIDevice.current.batteryLevel
    if level < 0 { throw BatteryUnavailableError("No battery information.") }
    return Double(level)
    #else
    throw BatteryUnavailableError("Battery monitoring is not implemented on macOS.")
    #endif
  }

  private func status(level: Double) throws -> BatteryStatus {
    #if canImport(UIKit)
    let state: ChargeState
    switch UIDevice.current.batteryState {
    case .charging: state = .charging
    case .full: state = .full
    default: state = .discharging
    }
    #else
    let state = ChargeState.discharging
    #endif
    // A synchronous call into C#. It is legal here because this runs on the main thread.
    let threshold = try BatteryHost.lowThreshold()
    return BatteryStatus(level: level, state: state, isLow: level < threshold)
  }
}

@MainActor enum AcmeBatteryPlugin {
  private static var implementation: BatteryImpl?

  static func register() {
    guard implementation == nil else { return }
    let implementation = BatteryImpl()
    self.implementation = implementation
    BatteryApiChannel.register(implementation)
  }
}
```

What to notice:

- `measure` is `async`; `Task.checkCancellation()` and `Task.sleep` throw when C#
  cancels the token, and the glue does not reply to a cancelled call.
- Throwing `BatteryUnavailableError` replies with the code `battery.unavailable`,
  which C# throws as `BatteryUnavailableException`. Any other thrown error replies
  `native_error`.
- `BatteryHost.lowThreshold()` is a synchronous call into C#. It is legal here
  because the code runs on the main thread; off it the call fails with `wrong_thread`.
- `watch` returns a `NativeStreamCancellation` that runs when C# stops listening.
  `sink.success` may be called from any thread. Do not emit more than 64 events
  faster than C# reads them (see [streams](plugin-channels.md#streams)).

**Kotlin** (`Platform/Android/AcmeBatteryPlugin.kt`):

```kotlin
package com.dotnative.plugins

import android.app.Activity
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.os.BatteryManager
import android.os.Build
import com.acme.battery.*

private class BatteryImpl(private val activity: Activity) : BatteryApi {
    override fun deviceModel(): String = Build.MODEL

    override fun measure(samples: Int, result: NativeResult<BatteryStatus>) {
        // measure runs on the main thread, where the synchronous callback into C# is legal.
        val threshold = BatteryHost.lowThreshold()
        val count = maxOf(samples, 1)
        val worker = Thread {
            try {
                var total = 0.0
                repeat(count) {
                    total += level() ?: throw BatteryUnavailableException("No battery information.")
                    Thread.sleep(100)
                }
                result.success(status(total / count, threshold))
            } catch (_: InterruptedException) {
                // Cancelled: the SDK has already completed the call on the C# side.
            } catch (error: Exception) {
                result.failure(error)
            }
        }
        result.onCancel { worker.interrupt() }
        worker.start()
    }

    override fun watch(sink: NativeStreamSink<BatteryStatus>): NativeCancellable {
        val receiver = object : BroadcastReceiver() {
            override fun onReceive(context: Context, intent: Intent) {
                val level = level(intent) ?: return
                sink.success(status(level, BatteryHost.lowThreshold(), intent))
            }
        }
        // A sticky broadcast: the current state arrives immediately, then on every change.
        activity.registerReceiver(receiver, IntentFilter(Intent.ACTION_BATTERY_CHANGED))
        return NativeCancellable { activity.unregisterReceiver(receiver) }
    }

    private fun sticky(): Intent? =
        activity.registerReceiver(null, IntentFilter(Intent.ACTION_BATTERY_CHANGED))

    private fun level(intent: Intent? = sticky()): Double? {
        val level = intent?.getIntExtra(BatteryManager.EXTRA_LEVEL, -1) ?: -1
        val scale = intent?.getIntExtra(BatteryManager.EXTRA_SCALE, -1) ?: -1
        return if (level < 0 || scale <= 0) null else level.toDouble() / scale
    }

    private fun status(level: Double, threshold: Double, intent: Intent? = sticky()): BatteryStatus {
        val state = when (intent?.getIntExtra(BatteryManager.EXTRA_STATUS, -1)) {
            BatteryManager.BATTERY_STATUS_CHARGING -> ChargeState.Charging
            BatteryManager.BATTERY_STATUS_FULL -> ChargeState.Full
            else -> ChargeState.Discharging
        }
        return BatteryStatus(level, state, level < threshold)
    }
}

class AcmeBatteryPlugin(activity: Activity) {
    init {
        BatteryApiChannel.register(BatteryImpl(activity))
    }
}
```

`measure` runs on the main thread, so the host call is made there before the work
moves to a worker thread; the worker completes `result` (thread-safe), and
`onCancel` interrupts it. The class is in package `com.dotnative.plugins`, which
is where the generated registration looks for the entry; the generated types live
in `com.acme.battery`.

**C++** (`Platform/Linux/AcmeBatteryPlugin.cpp`; `Platform/Windows` holds a copy that
differs only in how the battery is read, which this snippet does on Linux through
sysfs):

```cpp
#include <DotNativePlugins.hpp>

#include "Acme.Battery.Contracts.g.hpp"

#include <atomic>
#include <chrono>
#include <fstream>
#include <memory>
#include <optional>
#include <thread>

namespace Acme::Battery {

class BatteryImpl : public BatteryApi {
public:
  std::string deviceModel() override { return "Linux"; }

  void measure(int32_t samples, dotnative::Completer<BatteryStatus> result) override {
    // measure runs on the UI thread, where the synchronous callback into C# is legal.
    const double threshold = BatteryHost::lowThreshold();
    auto cancelled = std::make_shared<std::atomic<bool>>(false);
    result.OnCancel([cancelled] { *cancelled = true; });
    const int32_t count = samples > 0 ? samples : 1;
    // The completer is thread-safe: Success and Failure marshal back to the UI thread.
    std::thread([result, cancelled, count, threshold] {
      double total = 0;
      for (int32_t i = 0; i < count && !*cancelled; ++i) {
        auto level = ReadLevel();
        if (!level) {
          result.Failure(BatteryUnavailableException("No battery information."));
          return;
        }
        total += *level;
        std::this_thread::sleep_for(std::chrono::milliseconds(100));
      }
      if (!*cancelled)
        result.Success(Status(total / count, threshold));
    }).detach();
  }

  std::function<void()> watch(dotnative::StreamSink<BatteryStatus> sink) override {
    const double threshold = BatteryHost::lowThreshold();
    auto stop = std::make_shared<std::atomic<bool>>(false);
    std::thread([sink, stop, threshold] {
      while (!*stop) {
        if (auto level = ReadLevel())
          sink.Success(Status(*level, threshold));
        else {
          sink.Failure(BatteryUnavailableException("No battery information."));
          return;
        }
        std::this_thread::sleep_for(std::chrono::seconds(5));
      }
    }).detach();
    return [stop] { *stop = true; };
  }

private:
  static std::optional<double> ReadLevel() {
    std::ifstream file("/sys/class/power_supply/BAT0/capacity");
    int percent = 0;
    if (!(file >> percent))
      return std::nullopt;
    return percent / 100.0;
  }
  static BatteryStatus Status(double level, double threshold) {
    return BatteryStatus{level, ChargeState::Discharging, level < threshold};
  }
};

} // namespace Acme::Battery

void AcmeBatteryPlugin(const dotnative::PluginRegistrar &registrar) {
  static auto implementation = std::make_shared<Acme::Battery::BatteryImpl>();
  Acme::Battery::BatteryHost::Register(registrar);
  Acme::Battery::RegisterBatteryApi(registrar, implementation);
}
```

Registration runs once on the UI thread. `BatteryHost::Register` must be called
before native code makes asynchronous host calls from other threads. Both
generated headers (`Platform/Windows`, `Platform/Linux`) are identical, and
`Acme.Battery.Contracts.g.hpp` is found next to the `.cpp`; only `*.cpp` files are compiled by
the desktop plugin build.

### 4. Register and use it from C#

The generated `AddBatteryApi()` registers the client. Wrap it in the plugin's own
`Add...` extension, and register the callback implementation when the application
starts (an `IApplicationInitializer` runs once after the first frame is mounted):

```csharp
using System;
using System.Threading;
using System.Threading.Tasks;
using DotNative;
using DotNative.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Acme.Battery;

public static class AcmeBatteryServices
{
    public static IServiceCollection AddAcmeBattery(this IServiceCollection services)
    {
        services.AddBatteryApi(); // generated: registers IBatteryApi
        services.TryAddSingleton<IBatteryHost, DefaultBatteryHost>();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IApplicationInitializer, BatteryHostRegistration>()
        );
        return services;
    }
}

internal sealed class DefaultBatteryHost : IBatteryHost
{
    public double LowThreshold() => 0.2;
}

internal sealed class BatteryHostRegistration(IPlatformChannels channels, IBatteryHost host)
    : IApplicationInitializer,
        IDisposable
{
    private IDisposable? _registration;

    public Task InitializeAsync(CancellationToken stopping)
    {
        _registration = BatteryHostCallback.Register(channels, host); // generated
        return Task.CompletedTask;
    }

    public void Dispose() => _registration?.Dispose();
}

public sealed class BatteryViewModel(IBatteryApi battery)
{
    public string Model { get; private set; } = "";
    public BatteryStatus? Status { get; private set; }
    public string? Error { get; private set; }

    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        Model = battery.DeviceModel(); // synchronous: returns before the next line runs
        try
        {
            Status = await battery.MeasureAsync(samples: 5, cancellationToken);
            Error = null;
        }
        catch (BatteryUnavailableException error)
        {
            Error = error.Message;
        }
        catch (OperationCanceledException) { }
    }

    public async Task WatchAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var status in battery.WatchAsync(cancellationToken))
                Status = status;
        }
        catch (OperationCanceledException) { }
    }
}
```

The application references the plugin and calls `builder.Services.AddAcmeBattery()`.
Inject `IBatteryApi` (or your own service built on it) and call it:

- a synchronous call made on the UI thread of a release build runs the native handler inline and never blocks;
- `await battery.MeasureAsync(5, token)` completes as cancelled when the token is
  cancelled, and throws `BatteryUnavailableException` when native replies
  `battery.unavailable`;
- `await foreach` over `WatchAsync(token)` subscribes; leaving the loop unsubscribes
  and runs the native cancellation. Only one consumer per stream at a time.

The first call on the channel performs the contract handshake. If the native side was
built from a different contract, the call throws `NativeContractMismatchException`.

### 5. Change the contract

Edit the interface (say, add `int Cores();`). Without regenerating, the build fails:

```text
BatteryContract.cs(22,18): error DNCH100: Native contract files are stale: acme.battery v1 is 5f2d5248e53d0325 but dotnative/contracts.lock has 89bc444ce5abe720. Run 'dotnative plugin generate'.
```

Run `dotnative plugin generate` again, implement the new member in Swift, Kotlin and
C++ (the compilers now refuse the missing member), and commit the regenerated files.
In CI run `dotnative plugin generate --project <dir> --check`: it writes nothing and
exits non-zero, listing missing or changed files and the hash change per contract.

Keep generated files and `dotnative/contracts.lock` in regular directories within the
project. The generator rejects symbolic links and other reparse points along those
output paths. When a rename leaves an obsolete generated file, the generator compares
its SHA-256 with the previous lock before deleting it. If the file has local edits,
move it aside, keep any custom code in a separate implementation file, then rerun
`dotnative plugin generate`. The generator can overwrite files it still generates.

Because the C# client and the native code of a plugin ship in one package, they are
normally generated from the same contract. Bump `Version` (`[NativeChannel("acme.battery", Version = 2)]`)
when native implementations of the old shape can still be in the field, for example
a plugin whose native side is replaced independently, or a contract you promised to
keep stable: a new version is a new channel ID, and the handshake reports
`contract_mismatch` naming both versions instead of failing on a decoding error. A
hash change alone is enough to make the handshake refuse an out-of-date native
build. To keep an existing hand-written protocol working, keep method names and
argument and result shapes unchanged (FilePicker's contract does).

Native source edits require restarting the CLI session; C# UI edits use hot reload.

### 6. Test it

**Fake transport (C#, no device).** `PlatformChannels` takes an `IUiDispatcher` and an
`IPluginTransport`. A transport that answers requests inline exercises the generated
client end to end, including the handshake. This program, compiled and run against the
`Acme.Battery` project above, prints `Pixel 9` and then `battery.unavailable: No battery information.`:

```csharp
using System.Buffers.Binary;
using Acme.Battery;
using DotNative;
using DotNative.Plugins;
using Microsoft.Extensions.DependencyInjection;

var native = new FakeNative();
var channels = new PlatformChannels(new InlineDispatcher(), native);
native.Channels = channels;
var provider = new ServiceCollection()
    .AddSingleton<IPlatformChannels>(channels)
    .AddBatteryApi()
    .BuildServiceProvider();
var battery = provider.GetRequiredService<IBatteryApi>();

Console.WriteLine(battery.DeviceModel()); // "Pixel 9"
native.Fail = true;
try
{
    await battery.MeasureAsync(3);
}
catch (BatteryUnavailableException error)
{
    Console.WriteLine($"{error.Code}: {error.Message}");
}

internal sealed class InlineDispatcher : IUiDispatcher
{
    public bool CheckAccess() => true;

    public void Post(Action action) => action();
}

internal sealed class FakeNative : IPluginTransport
{
    private static readonly ChannelId Meta = NamedChannels.GetId("acme.battery#contract");
    public PlatformChannels? Channels;
    public bool Fail;

    public void SendPlugin(ReadOnlySpan<byte> message)
    {
        var id = BinaryPrimitives.ReadInt64LittleEndian(message);
        var channel = BinaryPrimitives.ReadUInt32LittleEndian(message[8..]);
        var kind = BinaryPrimitives.ReadUInt32LittleEndian(message[12..]);
        if (kind != 1)
            return; // cancel
        var call = (Dictionary<string, object?>)PluginCodec.Decode(message[16..])!;
        uint status = 0;
        object? value = null;
        switch ((string)call["method"]!)
        {
            case "describe" when channel == Meta.Value:
                value = new Dictionary<string, object?>
                {
                    ["version"] = 1L,
                    ["hash"] = BatteryApiRegistration.Contract.Hash,
                    ["generator"] = 1L,
                };
                break;
            case "deviceModel":
                value = "Pixel 9";
                break;
            case "measure" when Fail:
                status = 1;
                value = new Dictionary<string, object?>
                {
                    ["code"] = "battery.unavailable",
                    ["message"] = "No battery information.",
                };
                break;
        }
        var body = PluginCodec.Encode(value);
        var reply = new byte[12 + body.Length];
        BinaryPrimitives.WriteInt64LittleEndian(reply, id);
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(8), status);
        body.CopyTo(reply, 12);
        Channels!.AcceptReply(reply);
    }
}
```

`tests/DotNative.Tests/TypedChannelTests.cs` has a fuller harness (replies from another
thread, remote-style sync waits, cancellation, host callbacks). Other ways to test:

- **Generator and codec tests.** `dotnet run --project tests/DotNative.Contracts.Tests`
  and `dotnet run --project tests/DotNative.Contracts.IntegrationTests`.
- **Native implementation tests.** Swift and C++ host tests compile the SDK with a
  generated file (`tests/native/contracts/swift-contract-test.swift`,
  `cpp-contract-test.cpp`, `cpp-contract-sample-test.cpp`, and `kotlin-jvm/run.sh`
  for Kotlin on a plain JVM); copy the pattern to test your implementation without a
  device.
- **Device runner.** `plugins/DotNative.ContractSample` implements the reference contract
  (every type, sync, async, cancellation, streams, callbacks, typed errors, handshake
  mismatch) and `tests/native/ContractApp` calls all of it:

  ```sh
  python3 tests/native/contracts/run-contract-app.py --platform mac            # or ios, android
  python3 tests/native/contracts/run-contract-app.py --platform mac --preview  # hot-reload mode
  ```

  Results are written to `tests/native/contracts/results/<platform>-<release|preview>-<date>.json`.
  Recorded results exist for macOS, the iOS simulator and the Android emulator, release and preview.

#### What the snippets were checked with

The contract was run through `dotnative plugin generate`, the C# was built against
the generated client, and the native snippets were compiled against the generated files
and the SDK sources in `native/plugins`: Swift with
`swiftc -typecheck -swift-version 5 -parse-as-library native/plugins/apple/*.swift Acme.Battery.Contracts.g.swift AcmeBatteryPlugin.swift`
for macOS and for the iOS simulator SDK, Kotlin with the Kotlin compiler against
`android.jar` (API 35) and the SDK Kotlin files, C++ with
`c++ -std=c++17 -fsyntax-only -Wall -Wextra -I native/plugins/cpp`. They were
type-checked, not run on a device or emulator, and the Windows C++ copy was not compiled.

## Untyped channels and desktop C++

Use a readable channel name in C#, Swift, Kotlin and C++:

```csharp
var channel = channels.Get("dotnative.acme.device");
```

```swift
let channel = NativeChannels.channel("dotnative.acme.device")
```

```kotlin
val channel = NativeChannels.channel("dotnative.acme.device")
```

```cpp
auto& channel = registrar.Channel("dotnative.acme.device");
```

Version defaults to 1. Use the same name and version in the C# facade and each
native implementation. The SDK derives a numeric ID internally from UTF-8
`name/vN`; plugin authors do not assign transport IDs or generate channel files.
The codec supports null, bool, Int64, double, UTF-8 strings, bytes, lists and
string-keyed maps. Double is tag 8, so ship matching managed/native runtime versions.
Limits remain 1 MiB, 16 levels and 4096 collection entries. A typed contract
generates this plumbing for you; see [plugin channels](plugin-channels.md) for
both layers.

Windows/Linux use `native/plugins/cpp/DotNativePlugins.hpp`:

```cpp
void AcmeDevicePlugin(const dotnative::PluginRegistrar& registrar) {
    void* window = registrar.NativeWindow(); // borrowed HWND / GtkWindow*
    registrar.Channel("dotnative.acme.device").Handle("read",
        [window](const dotnative::Value& arguments, std::shared_ptr<dotnative::Reply> reply) {
            reply->Success("native result");
        });
}
```

Handlers run on the renderer UI thread. Keep the shared reply for asynchronous
work; C++ replies can complete on a worker thread and only the first terminal
reply wins. `OnCancel`/`OnReset` release plugin-owned operations. Set cancellation
handlers on the UI thread. The window is borrowed and must not be destroyed or
used after the host closes. This is service access to the existing window, not a
custom-widget registration API.

Compile native desktop inputs on their target OS:

```sh
dotnative plugin build --project ../Acme.Device --platform mac
# --platform windows or --platform linux on those operating systems
```

Windows needs a Visual Studio Developer PowerShell with `cl` and `lib`, plus the
MSVC Rust target. Linux needs a C++17 compiler, ar, pkg-config and GTK 4.8+ development
headers. macOS needs Xcode. Run native-only apps with the usual
`run <platform> --hot-reload --project <app>` command. The CLI builds and statically
links each app's native registrations. Windows/Linux release-distribution
packaging is still experimental; this command uses the desktop preview host.

## Package and select native implementations automatically

NuGet plugins that need native source should ship a manifest at
`dotnative/plugin.json` and include their platform sources in the package:

```json
{
  "id": "Acme.Device",
  "kind": "native",
  "entry": "AcmeDevicePlugin"
}
```

`kind` is `native` or `managed`; native entries must name a valid registration
function. A typed plugin adds `"kotlinPackage"` (the package of the generated
`Acme.Battery.Contracts.g.kt`; see [Write a typed channel](#1-write-the-contract)). The CLI
reads package manifests from restored `project.assets.json`,
then selects source for the requested OS. Source `ProjectReference`s continue
to work for local development. Consumers add the package reference without
editing app code or copying native implementation files. Package IDs must
match the manifest IDs.

A typed plugin packs its generated files with the rest of `Platform/**`
(`Acme.Battery.Contracts.g.swift`, `.kt` and `.hpp` sit beside the
hand-written sources, so the `buildTransitive` globs that select `*.swift`, `*.kt`
and `*.cpp` already include them) and, as `plugins/DotNative.FilePicker` does,
`dotnative/contracts.lock`:

```xml
<None Update="Platform/**/*;buildTransitive/**/*" Pack="true" PackagePath="%(Identity)" />
<None Update="dotnative/plugin.json" Pack="true" PackagePath="dotnative/plugin.json" />
<None Update="dotnative/contracts.lock" Pack="true" PackagePath="dotnative/contracts.lock" />
```

The staleness check (`DNCH100`) runs only while building the plugin project;
applications that reference the package are not affected. The generated registration
calls the Android entry without an import, so its file must declare
`package com.dotnative.plugins`.

This contract selects implementation source and registration. It does not yet
automatically merge arbitrary Android Gradle dependencies, entitlements,
usage-description strings or custom compiler options. Declared iOS binary SDKs,
resource bundles and SDK privacy manifests use the Apple dependency contract below. A plugin requiring such metadata must state that limitation clearly
and fail its build rather than silently omitting a dependency. Windows/Linux
native release packaging remains experimental even though the desktop preview
CLI can compile their plugin sources on the corresponding OS.

## NativeAOT compatibility

Each managed plugin library should set `<IsAotCompatible>true</IsAotCompatible>`
in its own project file. This enables trimming and AOT analyzers; it is a
compatibility declaration, not an instruction to AOT-compile the library by
itself. The app controls NativeAOT publish with `<PublishAot>true</PublishAot>`
and the target RID. The publish step analyzes the app and its package
dependencies together. Keep reflection and runtime code generation out of
plugin paths, and fix or explicitly justify analyzer warnings before claiming
support. Generated typed clients use no reflection and no JSON.

The current first-party C# service packages set `IsAotCompatible`, but they
target `net10.0`; that property alone does not prove every RID publishes or runs.
Native source plugins have a separate build/link contract through their plugin
manifest and transitive native inputs. The manifest's `kind` field is not an
AOT flag. Validate NativeAOT publish and runtime per OS/RID before marking a
platform confirmed.

## Create a C# platform plugin

```sh
dotnative plugin new --kind managed --name Acme.Platform --output ../Acme.Platform
```

This creates `NativeService` as a partial class with real platform implementations:

| Platform | Target | API used by the generated example |
| --- | --- | --- |
| Android | net10.0-android | Android.OS.Build |
| iOS | net10.0-ios | UIKit.UIDevice |
| macOS | net10.0-macos | Foundation.NSProcessInfo |
| Windows | net10.0-windows10.0.19041.0 | Windows.System.Profile |
| Linux | net10.0 | LibraryImport into libc |

`PlatformSources.targets` selects one platform's C# files and excludes the fallback.
Use partial classes/interfaces and normal DI. `UseMaui` is not set. Linux selection
uses `DotNativeBindingsPlatform=linux`; a plain net10.0 build intentionally uses
the unsupported-platform fallback. Android C# SDK bindings with NativeAOT are
**experimental** (`DNPLUGIN001`, plus the Android SDK's XA1040 warning).

Reference the plugin from an app, call `builder.UseAcmePlatform()`, then:

```sh
dotnative run mac --bindings --project <app>
dotnative run linux --bindings --project <app>
dotnative run windows --bindings --project <app>
dotnative run android --bindings --project <app> --device emulator-5554
dotnative run ios --bindings --project <app> --device <simulator-UDID>
```

Use `--dotnet <SDK-executable>` to select the SDK with installed platform workloads,
and `--build-only` to build without launching. Apple/mobile bindings currently use
an Apple Silicon host; iOS bindings execution here targets the simulator. Swift /
Kotlin / C++ and managed service plugins can be referenced by the same app.

The bindings adapter accepts source apps with literal project references and a
`DotNativeStartupType`. New apps and plugin examples select the `App` class in
`App.cs`. Projects without this property default to `<RootNamespace>.Program`. The adapter creates an
isolated build project; arbitrary app MSBuild customizations, app resources,
manifest edits and custom build targets are not automatically forwarded. Library
project references retain their own project build configuration. See
[platform-bindings.md](platform-bindings.md) for runtime ownership. In particular,
Windows/Linux C# services run in the managed host process, not in the renderer's
UI process. MAUI `ViewHandler` is not an implemented DotNative API.

## Untyped event streams

Native producers use `NativeEventChannel("dotnative.sensors.accelerometer", ...)`
with the channel name directly. The channel
registers `listen`, `next` and `cancel` handlers on `NativeChannels`. C# consumes
events with `new EventChannel(channels, "dotnative.sensors.accelerometer").ReadAllAsync(...)`.
A typed contract declares the same thing as an `IAsyncEnumerable<T>` method and
generates both ends.

Each subscription allows one consumer and one pending read. The FIFO holds at
most 64 events. Overflow or a terminal error stops the producer and returns a
structured `PluginException`. Cancellation, iterator disposal and renderer reset
stop native resources; sinks from an earlier subscription are ignored.

Apple producers emit typed `PluginValue` values on the main actor. Android sinks
marshal worker emissions onto the UI thread. Both use DotNative's `PluginCodec`
and request/reply transport. Desktop authors use `DotNativeEvents.hpp`.

## Repeatable tests

```sh
# Tests real C++ + C# NativeAOT calls, including a native window and libc/WinRT.
# Linux: run under a desktop session or xvfb-run -a.
python3 tests/native/run-desktop-plugin-test.py

# Stage a mobile/macOS mixed plugin app; then run with --bindings as above.
python3 tests/native/stage-plugin-app.py /tmp/plugin-app --managed
```

Native channel checks cover lifecycle, ordered events, cancellation and overflow.
C++ unit tests additionally check bounds,
invalid UTF-8, duplicate map keys, cancellation, reset and duplicate completion.
The desktop CI workflow runs these on Linux and Windows; local Linux Xvfb results
do not establish compositor behavior or high-refresh-rate performance.

Typed contracts have their own suites; see
[Test it](#6-test-it) above and the CI steps in `scripts/ci/jobs/core.sh` (generator,
integration tests and `plugin generate --check` on `plugins/DotNative.ContractSample`)
and `scripts/ci/jobs/apple.sh` (Swift and C++ host tests).

## Android plugin dependencies

A native plugin can ship `Platform/Android/dependencies.gradle` containing Gradle
`dependencies { implementation ... }` declarations. The CLI stages this script
during Android preview builds. For app publish, expose the
file as a `DotNativeAndroidGradle` item in the package's buildTransitive targets;
DotNative generates `plugin-dependencies.gradle`, which the Android runner applies.
The generated file is replaced on publish, including when all dependencies are
removed. Declare sources as `DotNativeNativeSource` and registration as
`DotNativePluginEntry`. Source ProjectReferences require explicitly importing
these targets for app publish; NuGet imports buildTransitive targets automatically.

This provides dependency declarations, not manifest/resource/entitlement merging.

## Declarative iOS binary SDK dependencies

Native iOS plugins may ship `Platform/iOS/apple-dependencies.json` with schema
version 1. The CLI and DotNative.App publish tool use the same resolver. NuGet
plugins expose the manifest from their `buildTransitive` targets:

```xml
<DotNativeAppleDependencyManifest Include="$(MSBuildThisFileDirectory)../Platform/iOS/apple-dependencies.json" />
```

Source ProjectReferences must import the plugin targets for publish, as with
`DotNativeNativeSource`. The preview CLI discovers the conventional manifest
path alongside the plugin's iOS Swift sources.

A manifest has this shape (replace the illustrative checksum with the archive's
verified SHA-256 before use):

```json
{
  "schemaVersion": 1,
  "dependencies": [{
    "id": "vendor-sdk",
    "version": "1.2.3",
    "url": "https://vendor.example/sdk-1.2.3.zip",
    "sha256": "0000000000000000000000000000000000000000000000000000000000000000",
    "xcframeworks": ["VendorSDK.xcframework"],
    "resourceBundles": ["VendorResources.bundle"],
    "systemFrameworks": ["Security"]
  }]
}
```

The paths are exact archive-relative paths, without globs. Declare all binary
components required by the SDK; this is not a SwiftPM/CocoaPods source-package
resolver. `resourceBundles` and `systemFrameworks` are optional. Each dependency
ID must pin the same version, URL and checksum across plugins. Compatible
component/resource/system-framework selections are merged; conflicting pins fail
rather than choosing an arbitrary version.
Frameworks or bundles with the same destination must have identical contents.

The resolver verifies new and cached ZIP archives, selects `ios-arm64` or
`iossimulator-arm64` using XCFramework `AvailableLibraries` metadata, verifies the
binary architecture and deployment target, and validates cached extracted files.
Cache entries live outside NuGet packages in `~/.cache/dotnative/apple`; override
with `DOTNATIVE_APPLE_CACHE`. OS file locks serialize concurrent downloads and
extraction. Invalid checksums, missing/ambiguous slices, unsafe ZIP paths, selected
slice symlinks and unsupported manifest fields stop the build. A corrupt archive
must be removed and downloaded again; corrupt extracted files are rebuilt from
the verified archive. Verified archive caches support offline builds.

Static frameworks are linked; their nested resource bundles are copied into the
app. Bare framework `PrivacyInfo.xcprivacy` files are placed in named resource
bundles so multiple SDK privacy manifests are retained. Dynamic frameworks are
embedded, thinned to arm64 and signed before the app is signed. Framework-owned
resources remain in dynamic frameworks. A staging journal tracks owned paths so
removed dependencies leave no stale bundles and retries do not overwrite app-owned
resources. Generated .NET bindings projects receive equivalent NativeReference
and BundleResource items.

The iOS runner must include the **Embed native plugin resources** phase from the
current template. It runs the generated `plugin-bundle.sh` after linking and before
Xcode signs the app. Custom runners upgrading from older DotNative versions must
adopt this phase. Publish fails with `DNAPPLE001` if the standard runner lacks
it. A custom packager must explicitly set `DotNativeAppleBundleStagingHandled=true`
and invoke the generated script before signing. Preview simulator packaging uses the same staging implementation;
physical preview regenerates an equivalent Xcode phase.

The current manifest contract covers iOS arm64 device/simulator `.framework`
XCFrameworks. Raw `.a` XCFramework slices, macOS/Catalyst, source packages,
extensions, entitlements, application Info.plist policy and privacy declarations
for the app's own code remain explicit integrations. Unsupported slices fail;
they are never silently packaged as another platform. Signed device push/ad E2E
verification is separate from compilation and bundle integrity tests.

Regression checks on macOS/Xcode:

```sh
dotnet run --project tests/AppleDependencies.Tests
python3 tests/native/test-notification-channels.py
python3 tests/native/test-empty-apple-registration.py
python3 tests/native/test-apple-staging-contract.py
# With the Firebase, GoogleMobileAds and LocalNotifications sibling repositories:
python3 tests/native/test-apple-sdk-bundle.py iossimulator-arm64
python3 tests/native/test-apple-sdk-bundle.py ios-arm64
```

The SDK bundle fixtures compile/link real SDKs, inspect bundled privacy resources
and verify ad-hoc signatures. They do not launch apps, request ads or send push
notifications. Firebase and GoogleMobileAds now use this manifest path instead
of plugin-specific `fetch.sh` scripts.

## Optional static plugin APIs

A plugin can use `PluginRuntime.Current` to obtain the current session's `Channels`
and renderer `Target`, without requiring application service registration. The context
is available during startup, UI/lifecycle callbacks and their async continuations.
It is execution-context scoped, not a global last-created application. Calls outside
that scope or after shutdown throw; independently started threads must receive an
explicit service. Resolve this context at each static call instead of caching it globally.
Keep injectable instance APIs for testing and custom configuration.
