using System.Diagnostics;
using System.Globalization;
using DotNative;
using DotNative.ContractSample;
using DotNative.Plugins;

namespace ContractApp;

internal sealed class ScenarioFailure(string message) : Exception(message);

/// <summary>The C# side of <see cref="ISampleHost"/>: what the native glue calls back into.</summary>
internal sealed class SampleHostImpl(IUiDispatcher dispatcher) : ISampleHost
{
    private int _addOnUi = -1;

    /// <summary>1 when the last sync <c>Add</c> callback ran on the UI thread, 0 when it did not.</summary>
    public int LastAddOnUiThread => Volatile.Read(ref _addOnUi);

    public int Add(int a, int b)
    {
        Volatile.Write(ref _addOnUi, dispatcher.CheckAccess() ? 1 : 0);
        return unchecked(a + b);
    }

    public string ThreadKind() => dispatcher.CheckAccess() ? "ui" : "background";

    public async Task<string> DecorateAsync(string text, CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        return "[" + text + "]";
    }

    public Task FailAsync(string code) =>
        code == "throw"
            ? throw new InvalidOperationException("host handler threw")
            : throw new NativeChannelException(code, "host failure " + code);

    public ValueTask<Point> MidpointAsync(Point a, Point b) =>
        new(new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2));
}

/// <summary>
/// The scenario suite. Every scenario has its own timeout and reports pass/fail with a detail
/// text. Scenarios run on the UI thread (the application's synchronization context).
/// </summary>
internal sealed class Suite
{
    private readonly IServiceProvider _services;
    private readonly PlatformChannels _channels;
    private readonly IUiDispatcher _dispatcher;
    private readonly ISampleApi _api;
    private readonly SampleHostImpl _host;
    private readonly string _mode;
    private readonly List<ScenarioResult> _results = [];

    internal Suite(IServiceProvider services, string mode)
    {
        _services = services;
        _mode = mode;
        _channels = (PlatformChannels)(
            (IPlatformChannels?)(services.GetService(typeof(IPlatformChannels)))
            ?? throw new InvalidOperationException("No IPlatformChannels in DI.")
        );
        _dispatcher = (IUiDispatcher)services.GetService(typeof(IUiDispatcher))!;
        _api = (ISampleApi)services.GetService(typeof(ISampleApi))!;
        _host = new SampleHostImpl(_dispatcher);
    }

    internal IReadOnlyList<ScenarioResult> Results => _results;

    internal event Action<ScenarioResult>? Completed;

    private bool Preview => _mode == "preview";

    // ---- helpers -----------------------------------------------------------------------------

    private static void Expect(bool condition, string message)
    {
        if (!condition)
            throw new ScenarioFailure(message);
    }

    private static void Equal<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new ScenarioFailure($"{what}: expected '{expected}', got '{actual}'");
    }

    private static async Task<TException> Throws<TException>(Func<Task> body, bool exact = false)
        where TException : Exception
    {
        try
        {
            await body();
        }
        catch (TException error)
        {
            if (exact && error.GetType() != typeof(TException))
                throw new ScenarioFailure(
                    $"expected exactly {typeof(TException).Name}, got {error.GetType().Name}: {error.Message}"
                );
            return error;
        }
        catch (Exception other)
        {
            throw new ScenarioFailure(
                $"expected {typeof(TException).Name}, got {other.GetType().Name}: {other.Message}"
            );
        }
        throw new ScenarioFailure($"expected {typeof(TException).Name} but the call succeeded");
    }

    private static TException ThrowsSync<TException>(Action body, bool exact = false)
        where TException : Exception
    {
        try
        {
            body();
        }
        catch (TException error)
        {
            if (exact && error.GetType() != typeof(TException))
                throw new ScenarioFailure(
                    $"expected exactly {typeof(TException).Name}, got {error.GetType().Name}: {error.Message}"
                );
            return error;
        }
        catch (Exception other)
        {
            throw new ScenarioFailure(
                $"expected {typeof(TException).Name}, got {other.GetType().Name}: {other.Message}"
            );
        }
        throw new ScenarioFailure($"expected {typeof(TException).Name} but the call succeeded");
    }

    private async Task Run(
        string name,
        int timeoutMilliseconds,
        Func<CancellationToken, Task<string?>> body,
        string? skip = null
    )
    {
        var watch = Stopwatch.StartNew();
        ScenarioResult result;
        var only = Environment.GetEnvironmentVariable("CONTRACT_APP_FILTER");
        if (
            only is not null
            && !only.Split(',').Any(part => name.Contains(part, StringComparison.Ordinal))
        )
            return;
        if (skip is not null)
            result = new(name, true, true, 0, "skipped: " + skip);
        else
        {
            using var cancellation = new CancellationTokenSource();
            try
            {
                var task = body(cancellation.Token);
                var finished = await Task.WhenAny(task, Task.Delay(timeoutMilliseconds));
                if (finished != task)
                {
                    cancellation.Cancel();
                    result = new(
                        name,
                        false,
                        false,
                        watch.ElapsedMilliseconds,
                        $"timeout after {timeoutMilliseconds} ms"
                    );
                }
                else
                    result = new(name, true, false, watch.ElapsedMilliseconds, await task ?? "ok");
            }
            catch (ScenarioFailure failure)
            {
                result = new(name, false, false, watch.ElapsedMilliseconds, failure.Message);
            }
            catch (Exception error)
            {
                result = new(
                    name,
                    false,
                    false,
                    watch.ElapsedMilliseconds,
                    $"{error.GetType().Name}: {error.Message}"
                );
            }
        }
        _results.Add(result);
        Completed?.Invoke(result);
    }

    private Task<T> OnBackground<T>(Func<T> body) => Task.Run(body);

    /// <summary>Decimal scale is not preserved by every native language, so compare by value.</summary>
    private static Scalars Norm(Scalars value) => value with { Money = Strip(value.Money) };

    private static Nullables Norm(Nullables value) =>
        value with
        {
            Money = value.Money is { } m ? Strip(m) : null,
            Scalars = value.Scalars is { } s ? Norm(s) : null,
        };

    // Swift's URL cannot represent the empty string ('URL(string: "")' is nil), so the Apple natives
    // reject an empty Uri with invalid_argument. The value generators produce one; replace it there.
    private static readonly bool NoEmptyUri = Report.Platform() is "ios" or "mac";

    private static Uri Link(Uri value) =>
        NoEmptyUri && value.OriginalString.Length == 0
            ? new Uri("empty-uri-stand-in", UriKind.Relative)
            : value;

    private static Scalars Wire(Scalars value) => value with { Link = Link(value.Link) };

    private static Nullables Wire(Nullables value) =>
        value with
        {
            Link = value.Link is { } l ? Link(l) : null,
            Scalars = value.Scalars is { } s ? Wire(s) : null,
        };

    private static decimal Strip(decimal value) => value / 1.0000000000000000000000000000m;

    // ---- scenarios ---------------------------------------------------------------------------

    internal async Task RunAllAsync()
    {
        await Run(
            "setup",
            5000,
            _ =>
            {
                Expect(_dispatcher.CheckAccess(), "the suite must start on the UI thread");
                return Task.FromResult<string?>(
                    $"mode={_mode}, thread={Environment.CurrentManagedThreadId}"
                );
            }
        );

        await Run(
            "sync.ui-thread",
            15000,
            _ =>
            {
                Equal(5, _api.Add(2, 3), "Add(2,3)");
                Equal(int.MinValue, _api.Add(int.MaxValue, 1), "Add wraps");
                _api.Reset();
                Equal("main", _api.ThreadName(), "ThreadName on the UI thread");
                return Task.FromResult<string?>("Add, Reset, ThreadName=main");
            }
        );

        await Run(
            "sync.ui-thread-no-tick",
            15000,
            async _ =>
            {
                // Work posted before the call can only run when the UI thread yields. A sync call from
                // the UI thread must return a reply without yielding (no dispatcher hop, no tick).
                var ran = false;
                _dispatcher.Post(() => ran = true);
                var name = _api.ThreadName();
                Expect(!ran, "posted UI work ran before the sync call returned");
                Equal("main", name, "ThreadName");
                await Task.Yield();
                return "posted work did not run during the sync call";
            },
            skip: Preview ? "release only (preview sync calls cross the connection)" : null
        );

        await Run(
            "sync.background-thread",
            15000,
            async _ =>
            {
                var name = await OnBackground(() => _api.ThreadName());
                Equal("main", name, "ThreadName from a background thread");
                var sum = await OnBackground(() => _api.Add(40, 2));
                Equal(42, sum, "Add from a background thread");
                return "native handler still ran on the UI thread";
            }
        );

        await Run(
            "sync.optional-defaults",
            15000,
            _ =>
            {
                Equal("p:1.5:-2:1:-", _api.Describe(new Point(1.5, -2)), "all defaults");
                Equal(
                    "q:1.50:-2.00:0:2",
                    _api.Describe(new Point(1.5, -2), Shade.Light, 2, "q"),
                    "explicit"
                );
                Equal(
                    "p:1.5:-2:99:-",
                    _api.Describe(new Point(1.5, -2), (Shade)99),
                    "unknown enum kept"
                );
                Equal(
                    "z:0:0:1:-",
                    _api.Describe(new Point(0, 0), prefix: "z"),
                    "named prefix, default shade"
                );
                return Task.FromResult<string?>("defaults and explicit values agree");
            }
        );

        await Run("sync.roundtrip-random", 60000, _ => RoundTrips(sync: true));
        await Run("async.roundtrip-random", 60000, _ => RoundTrips(sync: false));

        await Run(
            "async.ping-and-null",
            15000,
            async _ =>
            {
                await _api.PingAsync();
                var none = await _api.RoundTripCollectionsAsync(null);
                Expect(none is null, "null collections must round trip as null");
                var collections = Samples.Collections(new Random(7));
                var echoed = await _api.RoundTripCollectionsAsync(collections);
                Expect(Samples.Same(collections, echoed), "collections round trip");
                return "PingAsync, null and non-null collections";
            }
        );

        await Run(
            "errors.typed-and-undeclared",
            15000,
            async _ =>
            {
                var notFound = ThrowsSync<SampleNotFoundException>(
                    () => _api.FailSync("sample.not_found"),
                    exact: true
                );
                Equal("sample.not_found", notFound.Code, "interface-level code");
                var rejected = ThrowsSync<SampleRejectedException>(
                    () => _api.FailSync("sample.rejected"),
                    exact: true
                );
                Equal("detail", rejected.Details as string, "details kept");
                var other = ThrowsSync<NativeChannelException>(
                    () => _api.FailSync("sample.other"),
                    exact: true
                );
                Equal(
                    "sample.other",
                    other.Code,
                    "undeclared code stays a plain NativeChannelException"
                );
                var asyncNotFound = await Throws<SampleNotFoundException>(
                    () => _api.FailAsync("sample.not_found", "gone"),
                    exact: true
                );
                Equal("gone", asyncNotFound.Message, "async message");
                var asyncUndeclared = await Throws<NativeChannelException>(
                    () => _api.FailAsync("sample.rejected", "no"),
                    exact: true
                );
                Equal(
                    "sample.rejected",
                    asyncUndeclared.Code,
                    "method not declaring rejected throws the plain exception"
                );
                await Throws<SampleNotFoundException>(
                    () => _api.DelayAsync(-1, CancellationToken.None),
                    exact: true
                );
                return "interface-level, method-level and undeclared codes map as declared";
            }
        );

        await Run(
            "async.delay-and-cancel",
            20000,
            async token =>
            {
                Equal(30, await _api.DelayAsync(30, token), "short delay");
                using var cts = new CancellationTokenSource();
                var delay = _api.DelayAsync(10000, cts.Token);
                await Task.Delay(100, token);
                cts.Cancel();
                await Throws<OperationCanceledException>(() => delay);
                var deadline = Stopwatch.StartNew();
                var seen = false;
                while (!seen && deadline.ElapsedMilliseconds < 5000)
                {
                    seen = await _api.WasCancelledAsync();
                    if (!seen)
                        await Task.Delay(25, token);
                }
                Expect(seen, "native cancellation hook did not run within 5 s");
                return $"cancelled; native hook ran after {deadline.ElapsedMilliseconds} ms";
            }
        );

        await Run(
            "async.background-method",
            15000,
            async _ =>
            {
                Equal(
                    "background",
                    await _api.BackgroundThreadNameAsync(),
                    "[Background] native thread"
                );
                return "native handler ran off the UI thread";
            }
        );

        await Run(
            "stream.complete",
            20000,
            async token =>
            {
                var items = new List<Progress>();
                await foreach (var item in _api.CountAsync(5, 10, token))
                    items.Add(item);
                Equal(5, items.Count, "item count");
                for (var i = 0; i < items.Count; i++)
                {
                    Equal(i + 1, items[i].Step, "step");
                    Equal(5, items[i].Total, "total");
                    Equal("step " + (i + 1), items[i].Message, "msg member name mapping");
                }
                return "5 items, ended";
            }
        );

        await Run(
            "stream.cancel-midway",
            25000,
            async token =>
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
                var seen = 0;
                try
                {
                    await foreach (var item in _api.CountAsync(1000, 20, cts.Token))
                    {
                        if (++seen == 3)
                            cts.Cancel();
                    }
                }
                catch (OperationCanceledException) { }
                Expect(seen is >= 3 and < 50, $"received {seen} items");
                // The slot is free again: a new consumer works.
                var again = 0;
                await foreach (var _ in _api.CountAsync(2, 5, token))
                    again++;
                Equal(2, again, "stream after cancel");
                return $"cancelled after {seen} items; stream usable again";
            }
        );

        await Run(
            "stream.failing",
            20000,
            async token =>
            {
                var values = new List<int>();
                var error = await Throws<SampleNotFoundException>(async () =>
                {
                    await foreach (var value in _api.FailingStreamAsync(3, token))
                        values.Add(value);
                });
                Expect(
                    values.SequenceEqual([0, 1, 2]),
                    "values before failure: " + string.Join(",", values)
                );
                Equal("sample.not_found", error.Code, "error code");
                return "3 items then " + error.Message;
            }
        );

        await Run(
            "stream.second-consumer-busy",
            25000,
            async token =>
            {
                await using var first = _api.CountAsync(1000, 20, token).GetAsyncEnumerator(token);
                Expect(await first.MoveNextAsync(), "first consumer got no item");
                await using var second = _api.CountAsync(1000, 20, token).GetAsyncEnumerator(token);
                var error = await Throws<NativeChannelException>(async () =>
                    await second.MoveNextAsync()
                );
                Equal("busy", error.Code, "second consumer");
                return "second consumer rejected with busy";
            }
        );

        await Run(
            "callback.sync-ui",
            15000,
            _ =>
            {
                using var registration = SampleHostCallback.Register(_channels, _host);
                Equal(42, _api.CallbackSum(20, 22), "CallbackSum");
                Equal(1, _host.LastAddOnUiThread, "host Add ran on the UI thread");
                return Task.FromResult<string?>("native called C# inline and re-entrantly");
            }
        );

        await Run(
            "callback.sync-background",
            15000,
            async _ =>
            {
                using var registration = SampleHostCallback.Register(_channels, _host);
                var sum = await OnBackground(() => _api.CallbackSum(1, 2));
                Equal(3, sum, "CallbackSum from a background thread");
                Equal(1, _host.LastAddOnUiThread, "host Add ran on the UI thread");
                return "result 3";
            }
        );

        await Run(
            "callback.async-roundtrip",
            15000,
            async _ =>
            {
                using var registration = SampleHostCallback.Register(_channels, _host);
                Equal("[hello]", await _api.CallbackRoundTripAsync("hello"), "decorated text");
                Equal("[ünï ☃]", await _api.CallbackRoundTripAsync("ünï ☃"), "unicode");
                return "native awaited the C# handler";
            }
        );

        await Run(
            "callback.error-codes",
            15000,
            async _ =>
            {
                using var registration = SampleHostCallback.Register(_channels, _host);
                Equal(
                    "x.custom",
                    await _api.CallbackErrorAsync("x.custom"),
                    "NativeChannelException code"
                );
                Equal("exception", await _api.CallbackErrorAsync("throw"), "plain C# exception");
                return "error codes reached native";
            }
        );

        await Run(
            "callback.thread-kind",
            15000,
            async _ =>
            {
                using var registration = SampleHostCallback.Register(_channels, _host);
                Equal(
                    "background",
                    await _api.CallbackThreadKindAsync(),
                    "[Background] sync callback thread"
                );
                return "handler ran on a native background thread";
            }
        );

        await Run(
            "callback.missing-handler",
            15000,
            async _ =>
            {
                // No handler is registered: native sees missing_callback; the async call reports the code.
                Equal("missing_callback", await _api.CallbackErrorAsync("x"), "missing handler");
                var error = ThrowsSync<NativeChannelException>(() => _api.CallbackSum(1, 2));
                Equal("missing_callback", error.Code, "sync missing handler");
                return "missing_callback reported";
            }
        );

        await Run(
            "contract.mismatch",
            15000,
            async _ =>
            {
                var wrong = new NativeContract("dotnative.contract-sample", 1, "deadbeefdeadbeef");
                var channel = TypedChannel.Get(_channels, wrong);
                var error = await Throws<NativeContractMismatchException>(
                    () =>
                        channel.InvokeAsync(
                            "add",
                            new Dictionary<string, object?> { ["a"] = 1L, ["b"] = 2L }
                        ),
                    exact: true
                );
                var expected = SampleApiRegistration.Contract.Hash;
                Expect(
                    error.Message.Contains("deadbeefdeadbeef"),
                    "message lacks the C# hash: " + error.Message
                );
                Expect(
                    error.Message.Contains(expected),
                    "message lacks the native hash: " + error.Message
                );
                Equal(expected, error.ActualHash, "ActualHash");
                return error.Message;
            }
        );

        await Run(
            "limits.collection-and-payload",
            30000,
            async _ =>
            {
                // The codec allows 4096 entries per collection and 1 MiB per message.
                IReadOnlyList<int> Numbers(int count) => Enumerable.Range(0, count).ToList();
                Collections With(IReadOnlyList<int> numbers, string[]? names = null) =>
                    new(
                        numbers,
                        names ?? [],
                        [],
                        [],
                        new Dictionary<string, long>(),
                        new Dictionary<int, string>(),
                        new Dictionary<string, IReadOnlyList<Point>>(),
                        null
                    );
                var max = With(Numbers(4096));
                Expect(Samples.Same(max, _api.EchoCollections(max)), "4096 entries sync");
                Expect(
                    Samples.Same(max, await _api.RoundTripCollectionsAsync(max)),
                    "4096 entries async"
                );
                var big = With([], [new string('x', 700_000)]);
                Expect(Samples.Same(big, _api.EchoCollections(big)), "700 KB string sync");
                Expect(
                    Samples.Same(big, await _api.RoundTripCollectionsAsync(big)),
                    "700 KB string async"
                );
                var tooMany = With(Numbers(4097));
                var syncError = ThrowsSync<Exception>(() => _api.EchoCollections(tooMany));
                var asyncError = await Throws<Exception>(async () =>
                    await _api.RoundTripCollectionsAsync(tooMany)
                );
                var tooBig = With([], [new string('x', 1_100_000)]);
                var bigError = ThrowsSync<Exception>(() => _api.EchoCollections(tooBig));
                return $"limits ok; over-limit errors: {syncError.GetType().Name} / {asyncError.GetType().Name} / {bigError.GetType().Name}";
            }
        );

        await Run(
            "async.cancel-edges",
            20000,
            async token =>
            {
                using var already = new CancellationTokenSource();
                already.Cancel();
                await Throws<OperationCanceledException>(() =>
                    _api.DelayAsync(5000, already.Token)
                );
                using var late = new CancellationTokenSource();
                Equal(5, await _api.DelayAsync(5, late.Token), "delay that completes");
                late.Cancel(); // cancelling after completion is harmless
                using var immediate = new CancellationTokenSource();
                var pending = _api.DelayAsync(5000, immediate.Token);
                immediate.Cancel(); // before the call reached native code
                await Throws<OperationCanceledException>(() => pending);
                Equal(7, _api.Add(3, 4), "session still healthy");
                return "pre-cancelled, late and immediate cancellation";
            }
        );

        await Run(
            "stream.break-early",
            20000,
            async token =>
            {
                var seen = 0;
                await foreach (var _ in _api.CountAsync(1000, 10, token))
                {
                    if (++seen == 2)
                        break; // disposing the enumerator cancels the native stream
                }
                var again = 0;
                await foreach (var _ in _api.CountAsync(3, 5, token))
                    again++;
                Equal(3, again, "stream after break");
                return "break released the stream";
            }
        );

        await Run(
            "stream.fast-producer",
            30000,
            async token =>
            {
                // The native producer does not wait for the consumer (sinks are fire and forget), so the
                // SDK's 64-event buffer is the limit: a burst within it is delivered in order, a larger
                // one terminates the stream with the SDK's 'overflow' error (documented behaviour).
                var steps = new List<int>();
                await foreach (var item in _api.CountAsync(60, 0, token))
                    steps.Add(item.Step);
                Expect(
                    steps.SequenceEqual(Enumerable.Range(1, 60)),
                    $"60-event burst: received {steps.Count} events"
                );
                var error = await Throws<NativeChannelException>(async () =>
                {
                    await foreach (var _ in _api.CountAsync(300, 0, token)) { }
                });
                Equal("overflow", error.Code, "burst above the buffer limit");
                // The stream slot is free afterwards.
                var after = 0;
                await foreach (var _ in _api.CountAsync(2, 5, token))
                    after++;
                Equal(2, after, "stream after overflow");
                return "60-event burst delivered in order; 300-event burst fails with overflow: "
                    + error.Message;
            }
        );

        await Run(
            "stress.parallel-sync",
            60000,
            async token =>
            {
                var workers = Enumerable
                    .Range(0, 8)
                    .Select(worker =>
                        Task.Run(() =>
                        {
                            for (var i = 0; i < 100; i++)
                                if (_api.Add(worker, i) != worker + i)
                                    throw new ScenarioFailure("bad sum");
                        })
                    )
                    .ToArray();
                await Task.WhenAll(workers);
                return "8 threads x 100 sync calls";
            }
        );

        await Run(
            "stress.parallel-sync-callbacks",
            60000,
            async token =>
            {
                using var registration = SampleHostCallback.Register(_channels, _host);
                var workers = Enumerable
                    .Range(0, 8)
                    .Select(worker =>
                        Task.Run(() =>
                        {
                            for (var i = 0; i < 20; i++)
                                if (_api.CallbackSum(worker, i) != worker + i)
                                    throw new ScenarioFailure("bad callback sum");
                        })
                    )
                    .ToArray();
                await Task.WhenAll(workers);
                return "8 threads x 20 sync calls that call back into C# synchronously";
            }
        );

        await Run(
            "stress.concurrent-async-callbacks",
            60000,
            async token =>
            {
                using var registration = SampleHostCallback.Register(_channels, _host);
                var calls = Enumerable
                    .Range(0, 100)
                    .Select(async i =>
                        Equal(
                            $"[t{i}]",
                            await _api.CallbackRoundTripAsync("t" + i),
                            "concurrent callback"
                        )
                    )
                    .ToArray();
                await Task.WhenAll(calls);
                return "100 concurrent async callback round trips";
            }
        );

        await Run(
            "stress.mixed-sync-and-async-callbacks",
            60000,
            async token =>
            {
                using var registration = SampleHostCallback.Register(_channels, _host);
                var workers = Enumerable
                    .Range(0, 8)
                    .Select(worker =>
                        Task.Run(() =>
                        {
                            for (var i = 0; i < 100; i++)
                            {
                                if (_api.Add(worker, i) != worker + i)
                                    throw new ScenarioFailure("bad sum");
                                if (i % 10 == 0 && _api.CallbackSum(worker, i) != worker + i)
                                    throw new ScenarioFailure("bad callback sum");
                            }
                        })
                    )
                    .ToArray();
                var asyncCalls = Enumerable
                    .Range(0, 100)
                    .Select(async i =>
                        Equal(
                            $"[t{i}]",
                            await _api.CallbackRoundTripAsync("t" + i),
                            "concurrent callback"
                        )
                    )
                    .ToArray();
                await Task.WhenAll(workers.Concat(asyncCalls));
                return "8 threads x 100 sync calls (+80 sync callbacks) alongside 100 async callback round trips";
            }
        );

        await Run(
            "perf.sync-and-concurrent",
            120000,
            async token =>
            {
                var watch = Stopwatch.StartNew();
                var sum = 0L;
                for (var i = 0; i < 1000; i++)
                    sum += _api.Add(i, 1);
                var syncMs = watch.Elapsed.TotalMilliseconds;
                Equal(499500L + 1000, sum, "sum of 1000 sync calls");
                watch.Restart();
                var calls = Enumerable.Range(0, 200).Select(_ => _api.PingAsync()).ToArray();
                await Task.WhenAll(calls);
                var asyncMs = watch.Elapsed.TotalMilliseconds;
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"1000 sequential sync calls: {syncMs:0.0} ms ({syncMs / 1000 * 1000:0.0} us/call); 200 concurrent async calls: {asyncMs:0.0} ms"
                );
            },
            skip: Preview
                ? "release only (perf lines are not meaningful across the preview connection)"
                : null
        );
    }

    private async Task<string?> RoundTrips(bool sync)
    {
        var random = new Random(sync ? 20240601 : 20240602);
        const int iterations = 25;
        for (var i = 0; i < iterations; i++)
        {
            var scalars = Wire(Samples.Scalars(random));
            var echoed = sync
                ? _api.EchoScalars(scalars)
                : await _api.RoundTripScalarsAsync(scalars);
            if (!Samples.Same(Norm(scalars), Norm(echoed)))
                throw new ScenarioFailure(
                    $"Scalars #{i} differ: sent {Samples.Describe(scalars)} got {Samples.Describe(echoed)}"
                );
            var collections = Samples.Collections(random);
            var echoedCollections = sync
                ? _api.EchoCollections(collections)
                : await _api.RoundTripCollectionsAsync(collections);
            if (!Samples.Same(collections, echoedCollections))
                throw new ScenarioFailure($"Collections #{i} differ");
            if (sync)
            {
                var nullables = Wire(Samples.Nullables(random));
                var echoedNullables = _api.EchoNullables(nullables);
                if (!Samples.Same(Norm(nullables), Norm(echoedNullables)))
                    throw new ScenarioFailure($"Nullables #{i} differ");
            }
        }
        // Boundary values explicitly: all-null nullables and empty collections.
        var empty = new Collections(
            [],
            [],
            [],
            [],
            new Dictionary<string, long>(),
            new Dictionary<int, string>(),
            new Dictionary<string, IReadOnlyList<Point>>(),
            null
        );
        var emptyEcho = sync
            ? _api.EchoCollections(empty)
            : (await _api.RoundTripCollectionsAsync(empty))!;
        Expect(Samples.Same(empty, emptyEcho), "empty collections differ");
        if (sync)
        {
            var allNull = new Nullables(
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null
            );
            Expect(Samples.Same(allNull, _api.EchoNullables(allNull)), "all-null nullables differ");
        }
        return $"{iterations} seeded random values + boundaries ({(sync ? "sync" : "async")}); decimals compared by value";
    }
}
