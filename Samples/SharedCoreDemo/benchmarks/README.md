# Cove measurements

Measured on Windows 11 Pro 10.0.26300 x64, AMD Ryzen 7 3700X, 64 GB RAM, Visual Studio 2022 Build Tools x64, .NET SDK 10.0.405, Rust 1.94.0. Release NativeAOT, native WinUI renderer, one process, default window, no debugger. Local observations on a working desktop with normal filesystem caches. No claims about other hosts or larger applications.

## Reproduce

Publish the [Windows app](../README.md) first. Open an x64 developer PowerShell at the repository root and run the following commands.

~~~powershell
cd Samples/SharedCoreDemo
dotnet publish benchmarks/Interop.csproj -c Release -r win-x64
& ./benchmarks/bin/Release/net10.0/win-x64/publish/Interop.exe
cl /nologo /std:c11 /W4 /WX benchmarks/abi.c target/release/cove.dll.lib /Fotarget/release/abi.obj /Fetarget/release/abi.exe
& ./target/release/abi.exe
1..3 | ForEach-Object { & ./benchmarks/windows.ps1 -Burst }
~~~

The console executable exits with an error on a failed assertion. It uses the same C# bridge as Cove. Checks cover worker notification, deferred refresh, UTF-8 with embedded NUL, validation, coalescing, the 40-message window, repeated disposal, queued work after disposal and 100 create/subscribe/dispose cycles.

The C executable checks the public header against the DLL, including invalid UTF-8 and snapshot lifetime after mutation and disposal. It exits silently on success.

## Desktop observations

| Run | Window (ms) | Idle working set (bytes) | After burst (bytes) | Queue median / p95 / max (ms) |
| --- | ---: | ---: | ---: | ---: |
| 1 | 286 | 117735424 | 156803072 | 10.126 / 25.391 / 40.715 |
| 2 | 154 | 117342208 | 152129536 | 7.564 / 19.413 / 38.040 |
| 3 | 165 | 117530624 | 152268800 | 7.414 / 16.613 / 37.354 |

- The script times Start-Process to the first nonzero MainWindowHandle, polling at 5 ms intervals. Median 165 ms. This includes shell overhead and can precede the first paint. Rust separately simulates 600 ms of connection setup.
- WorkingSet64 samples the whole process after two seconds and again seven seconds later. Median 112.1 MiB idle and 145.2 MiB after 10,000 **additional** messages across five conversations, plus seed and scheduled traffic. Working set includes renderer, shared pages, allocators and transient UI work. It cannot isolate bytes per message.
- With COVE_MEASURE=1 the probe starts three seconds after construction. It injects 100 batches of 100 through Rust's receive path on the UI thread, scheduling the next timer 16 ms after each batch returns. Normal worker delivery continues. The callback coalesces refreshes. Only 40 bubbles are rendered at once.
- A thread-pool timer timestamps each post to IUiDispatcher. The UI records elapsed time on entry. Drop the initial sample and report the median, nearest-rank p95 and maximum of 100 delays. The test excludes timer lateness, synchronous burst duration and time to present a frame. It measures queue delay under this paced workload. It cannot establish input latency, frame rate or sustained throughput.

## Interop microbenchmark

Five rounds of one million calls each, Stopwatch elapsed time divided by count. The callback gets 1,000 warmup invocations. The read path is exercised by the preceding tests.

| Operation | ns per call, five rounds | Median |
| --- | --- | ---: |
| C# to Rust connection read, including mutex | 17.28, 18.39, 17.25, 17.86, 16.73 | 17.28 ns |
| Rust loop to static C# counter callback | 5.47, 5.17, 4.70, 5.00, 5.41 | 5.17 ns |

The reverse call uses the observer signature on the calling thread. It excludes worker attachment, GCHandle lookup, posting, snapshot copying and rendering. The two operations perform different work.
