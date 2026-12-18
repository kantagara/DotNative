using DotNative.ContractSample;
using DotNative.ContractTests;
using DotNative.Plugins;
using Microsoft.Extensions.DependencyInjection;

/// <summary>
/// The scenario registry: every scenario runs against a fresh session over both an in-process-style
/// and a remote-style transport.
/// </summary>
internal static partial class Scenarios
{
    private sealed record Scenario(
        string Name,
        Action<Rig> Body,
        Action<FakeNative>? Configure,
        TransportMode? Only
    );

    private static readonly List<Scenario> All = [];

    private static void Add(
        string name,
        Action<Rig> body,
        Action<FakeNative>? configure = null,
        TransportMode? only = null
    ) => All.Add(new Scenario(name, body, configure, only));

    internal static void Register(Action<string, Action> run)
    {
        DefineSync();
        DefineRoundTrips();
        DefineErrors();
        DefineCancellation();
        DefineStreams();
        DefineCallbacks();
        DefineContractIdentity();
        foreach (var mode in new[] { TransportMode.InProcess, TransportMode.Remote })
        foreach (var scenario in All)
        {
            if (scenario.Only is { } only && only != mode)
                continue;
            var label = mode == TransportMode.InProcess ? "in-process" : "remote";
            run(
                $"{scenario.Name} [{label}]",
                () =>
                {
                    using var rig = new Rig(mode, scenario.Configure);
                    scenario.Body(rig);
                }
            );
        }
    }

    // ---- the C# host implementation native calls into ----------------------------------------

    internal sealed class TestHost(Rig rig) : ISampleHost
    {
        public int AddThread;
        public int DecorateThread;
        public int ThreadKindThread;
        public volatile bool SawCancellation;
        public Exception? AddFailure;
        public Func<int>? Nested;
        public int NestedResult;
        public readonly List<string> Decorated = [];

        public int Add(int a, int b)
        {
            AddThread = Environment.CurrentManagedThreadId;
            if (AddFailure is { } failure)
                throw failure;
            if (Nested is { } nested)
                NestedResult = nested();
            return a + b;
        }

        public string ThreadKind()
        {
            ThreadKindThread = Environment.CurrentManagedThreadId;
            return rig.Ui.CheckAccess() ? "main" : "background";
        }

        public async Task<string> DecorateAsync(
            string text,
            CancellationToken cancellationToken = default
        )
        {
            DecorateThread = Environment.CurrentManagedThreadId;
            lock (Decorated)
                Decorated.Add(text);
            if (text == "wait")
            {
                try
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    SawCancellation = true;
                    throw;
                }
            }
            await Task.Yield();
            return text + "!";
        }

        public async Task FailAsync(string code)
        {
            await Task.Yield();
            if (code == "plain")
                throw new InvalidOperationException("boom");
            throw new NativeChannelException(code, "host says no", "info");
        }

        public ValueTask<Point> MidpointAsync(Point a, Point b) =>
            new(new Point((a.X + b.X) / 2, (a.Y + b.Y) / 2));
    }

    private static Dictionary<string, object?> Args(params (string Name, object? Value)[] fields) =>
        fields.ToDictionary(f => f.Name, f => f.Value, StringComparer.Ordinal);

    // ---- sync ---------------------------------------------------------------------------------

    private static void DefineSync()
    {
        Add(
            "sync methods: add, reset and the sync-over-async ping",
            rig =>
            {
                Check.Equal(5, rig.Api.Add(2, 3), "add");
                Check.Equal(-1, rig.Api.Add(int.MinValue, int.MaxValue), "add extremes");
                rig.Api.Reset();
                rig.Await(rig.Api.PingAsync());
            }
        );
        Add(
            "sync result that does not fit the declared type is invalid_data naming the path",
            rig =>
            {
                var error = Check.Throws<NativeChannelException>(() =>
                    rig.Api.Add(int.MaxValue, 1)
                );
                Check.Equal("invalid_data", error.Code, "code");
                Check.Contains(error.Message, "add.result", "path");
                Check.Contains(error.Message, "out of range for Int32", "reason");
            }
        );
        Add(
            "sync call on the UI thread runs on the platform UI thread and never blocks the dispatcher",
            rig =>
            {
                Check.Equal("main", rig.Api.ThreadName(), "thread name");
                Check.True(rig.Ui.CheckAccess(), "the test thread is the UI thread");
            }
        );
        Add(
            "sync call from a background thread is marshalled to the UI thread",
            rig =>
            {
                Check.Equal("main", rig.Background(() => rig.Api.ThreadName()), "thread name");
                Check.Equal(7, rig.Background(() => rig.Api.Add(3, 4)), "add");
            }
        );
        Add(
            "concurrent first sync calls from several threads each succeed",
            rig =>
            {
                var tasks = Enumerable
                    .Range(0, 6)
                    .Select(i => Task.Run(() => rig.Api.Add(i, i)))
                    .ToArray();
                rig.Await(Task.WhenAll(tasks));
                Check.Sequence([0, 2, 4, 6, 8, 10], tasks.Select(t => t.Result), "results");
            }
        );
        Add(
            "optional parameters: the client sends every argument and native defaults agree",
            rig =>
            {
                Check.Equal("p:1.5:2:1:-", rig.Api.Describe(new Point(1.5, 2)), "defaults");
                Check.Sequence(
                    ["point", "precision", "prefix", "shade"],
                    rig.Native.LastDescribeKeys,
                    "arguments on the wire"
                );
                Check.Equal(
                    "q:-0.5:1E+300:0:3",
                    rig.Api.Describe(new Point(-0.5, 1e300), Shade.Light, 3, "q"),
                    "explicit"
                );
                Check.Equal(
                    "p:0:0:7:-",
                    rig.Api.Describe(new Point(0, 0), (Shade)7),
                    "unknown enum value survives"
                );
            }
        );
        Add(
            "many interleaved sync and async calls",
            rig =>
            {
                for (var i = 0; i < 40; i++)
                {
                    Check.Equal(i + 1, rig.Api.Add(i, 1), "sync add");
                    if (i % 8 == 0)
                        rig.Await(rig.Api.PingAsync());
                }
            }
        );
    }

    // ---- round trips -------------------------------------------------------------------------

    private static void DefineRoundTrips()
    {
        Add(
            "echo scalars, nullables and collections (seeded random and boundary values, sync)",
            rig =>
            {
                for (var seed = 0; seed < 40; seed++)
                {
                    var random = new Random(1000 + seed);
                    var scalars = Samples.Scalars(random);
                    Check.True(
                        Samples.Same(scalars, rig.Api.EchoScalars(scalars)),
                        $"scalars seed {1000 + seed}"
                    );
                    var nullables = Samples.Nullables(random);
                    Check.True(
                        Samples.Same(nullables, rig.Api.EchoNullables(nullables)),
                        $"nullables seed {1000 + seed}"
                    );
                    var collections = Samples.Collections(random);
                    Check.True(
                        Samples.Same(collections, rig.Api.EchoCollections(collections)),
                        $"collections seed {1000 + seed}"
                    );
                }
            }
        );
        Add(
            "round trip scalars and collections (seeded random and boundary values, async)",
            rig =>
            {
                for (var seed = 0; seed < 40; seed++)
                {
                    var random = new Random(5000 + seed);
                    var scalars = Samples.Scalars(random);
                    Check.True(
                        Samples.Same(scalars, rig.Await(rig.Api.RoundTripScalarsAsync(scalars))),
                        $"scalars seed {5000 + seed}"
                    );
                    var collections = Samples.Collections(random);
                    Check.True(
                        Samples.Same(
                            collections,
                            rig.Await(rig.Api.RoundTripCollectionsAsync(collections))
                        ),
                        $"collections seed {5000 + seed}"
                    );
                }
                Check.True(
                    rig.Await(rig.Api.RoundTripCollectionsAsync(null)) is null,
                    "null round trips"
                );
            }
        );
        Add(
            "echo from a background thread",
            rig =>
            {
                var random = new Random(77);
                var scalars = Samples.Scalars(random);
                var echoed = rig.Background(() => rig.Api.EchoScalars(scalars));
                Check.True(Samples.Same(scalars, echoed), "scalars");
                var nullables = Samples.Nullables(random);
                Check.True(
                    Samples.Same(nullables, rig.Background(() => rig.Api.EchoNullables(nullables))),
                    "nullables"
                );
            }
        );
        Add(
            "all-null nullables and empty collections round trip",
            rig =>
            {
                var nullables = new Nullables(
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
                Check.True(Samples.Same(nullables, rig.Api.EchoNullables(nullables)), "nullables");
                var collections = new Collections(
                    [],
                    [],
                    [],
                    [],
                    new Dictionary<string, long>(),
                    new Dictionary<int, string>(),
                    new Dictionary<string, IReadOnlyList<Point>>(),
                    null
                );
                Check.True(
                    Samples.Same(collections, rig.Api.EchoCollections(collections)),
                    "collections"
                );
            }
        );
        Add(
            "values the codec cannot carry become invalid_data instead of crashing the call",
            rig =>
            {
                Tree tree = new("leaf", []);
                for (var i = 0; i < 12; i++)
                    tree = new Tree("n", [tree]);
                var deep = new Collections(
                    [],
                    [],
                    [],
                    [],
                    new Dictionary<string, long>(),
                    new Dictionary<int, string>(),
                    new Dictionary<string, IReadOnlyList<Point>>(),
                    tree
                );
                var sync = Check.Throws<NativeChannelException>(() =>
                    rig.Api.EchoCollections(deep)
                );
                Check.Equal("invalid_data", sync.Code, "sync nesting");
                var async = rig.Throws<NativeChannelException>(() =>
                    rig.Api.RoundTripCollectionsAsync(deep).AsTask()
                );
                Check.Equal("invalid_data", async.Code, "async nesting");
                var huge = Samples.Scalars(new Random(1)) with
                {
                    Text = new string('x', 2_000_000),
                };
                Check.Equal(
                    "invalid_data",
                    Check.Throws<NativeChannelException>(() => rig.Api.EchoScalars(huge)).Code,
                    "size"
                );
                Check.Equal(3, rig.Api.Add(1, 2), "the session still works");
            }
        );
    }

    // ---- errors ------------------------------------------------------------------------------

    private static void DefineErrors()
    {
        Add(
            "typed exceptions: method-level throws, interface-level throws and unknown codes",
            rig =>
            {
                var rejected = Check.Throws<SampleRejectedException>(
                    () => rig.Api.FailSync("sample.rejected"),
                    exact: true
                );
                Check.Equal("sample.rejected", rejected.Code, "code");
                Check.Equal("sync failure: sample.rejected", rejected.Message, "message");
                Check.Equal("detail", (string?)rejected.Details, "details");
                Check.Throws<SampleNotFoundException>(
                    () => rig.Api.FailSync("sample.not_found"),
                    exact: true
                );
                var unknown = Check.Throws<NativeChannelException>(
                    () => rig.Api.FailSync("other.code"),
                    exact: true
                );
                Check.Equal("other.code", unknown.Code, "unknown code");
                Check.True(
                    unknown is PluginException,
                    "NativeChannelException is a PluginException"
                );
            }
        );
        Add(
            "typed exceptions on async methods map only the declared codes",
            rig =>
            {
                var notFound = rig.Throws<SampleNotFoundException>(
                    () => rig.Api.FailAsync("sample.not_found", "gone"),
                    exact: true
                );
                Check.Equal("gone", notFound.Message, "message");
                // sample.rejected is declared on FailSync only, not on FailAsync.
                var rejected = rig.Throws<NativeChannelException>(
                    () => rig.Api.FailAsync("sample.rejected", "no"),
                    exact: true
                );
                Check.Equal("sample.rejected", rejected.Code, "code");
                var other = rig.Throws<NativeChannelException>(
                    () => rig.Api.FailAsync("whatever", "m"),
                    exact: true
                );
                Check.Equal("m", other.Message, "message");
                rig.Throws<SampleNotFoundException>(
                    () => rig.Api.DelayAsync(-1, CancellationToken.None),
                    exact: true
                );
            }
        );
        Add(
            "errors from a background-thread sync call surface on that thread",
            rig =>
            {
                var error = rig.Background(() =>
                {
                    try
                    {
                        rig.Api.FailSync("sample.rejected");
                        return null;
                    }
                    catch (Exception e)
                    {
                        return e;
                    }
                });
                Check.True(error is SampleRejectedException, "typed exception: " + error);
            }
        );
        Add(
            "a disposed session fails sync and async calls with ObjectDisposedException",
            rig =>
            {
                Check.Equal(2, rig.Api.Add(1, 1), "before disposal");
                rig.Channels.Dispose();
                Check.Throws<ObjectDisposedException>(() => rig.Api.Add(1, 1));
                rig.Throws<ObjectDisposedException>(() => rig.Api.PingAsync());
            }
        );
        Add(
            "dependency injection resolves a working client",
            rig =>
            {
                var services = new ServiceCollection();
                services.AddSingleton<IPlatformChannels>(rig.Channels);
                services.AddSampleApi();
                using var provider = services.BuildServiceProvider();
                var api = provider.GetRequiredService<ISampleApi>();
                Check.True(
                    ReferenceEquals(api, provider.GetRequiredService<ISampleApi>()),
                    "singleton"
                );
                Check.Equal(9, api.Add(4, 5), "add through DI");
                Check.Equal(
                    "background",
                    rig.Await(api.BackgroundThreadNameAsync()),
                    "async through DI"
                );
                var own = new ServiceCollection();
                own.AddSingleton<IPlatformChannels>(rig.Channels);
                own.AddSingleton<ISampleApi>(rig.Api);
                own.AddSampleApi();
                using var ownProvider = own.BuildServiceProvider();
                Check.True(
                    ReferenceEquals(rig.Api, ownProvider.GetRequiredService<ISampleApi>()),
                    "TryAdd keeps an existing registration"
                );
            }
        );
        Add(
            "background-marked async method runs off the UI thread natively",
            rig =>
                Check.Equal("background", rig.Await(rig.Api.BackgroundThreadNameAsync()), "thread")
        );
    }

    // ---- cancellation ------------------------------------------------------------------------

    private static void DefineCancellation()
    {
        Add(
            "an async call completes with its result",
            rig =>
            {
                Check.Equal(
                    20,
                    rig.Await(rig.Api.DelayAsync(20, CancellationToken.None)),
                    "result"
                );
                Check.True(!rig.Await(rig.Api.WasCancelledAsync()), "no cancellation hook ran");
            }
        );
        Add(
            "cancelling DelayAsync cancels the C# task and runs the native cancellation hook",
            rig =>
            {
                using var cancellation = new CancellationTokenSource();
                var delay = rig.Api.DelayAsync(60_000, cancellation.Token);
                rig.PumpUntil(() => rig.Native.PendingDelays == 1, "the native delay to start");
                cancellation.Cancel();
                rig.PumpUntil(() => delay.IsCompleted, "the cancelled task");
                Check.True(delay.IsCanceled, "task is cancelled");
                Check.Throws<OperationCanceledException>(() => delay.GetAwaiter().GetResult());
                Check.True(rig.Await(rig.Api.WasCancelledAsync()), "native cancellation hook ran");
                Check.Equal(0, rig.Native.PendingDelays, "delay released");
                Check.Equal(4, rig.Api.Add(2, 2), "the session still works");
            }
        );
        Add(
            "a token cancelled before the call never reaches native code",
            rig =>
            {
                using var cancellation = new CancellationTokenSource();
                cancellation.Cancel();
                var error = rig.Throws<OperationCanceledException>(() =>
                    rig.Api.DelayAsync(10, cancellation.Token)
                );
                Check.True(error is not null, "cancelled");
                rig.PumpFor(TimeSpan.FromMilliseconds(50));
                Check.True(!rig.Native.Calls.Contains("delay"), "no delay request");
            }
        );
        Add(
            "the shared handshake is not cancelled by the first caller's token",
            rig =>
            {
                using var cancellation = new CancellationTokenSource();
                var first = rig.Api.DelayAsync(10, cancellation.Token);
                cancellation.Cancel();
                rig.PumpUntil(() => first.IsCompleted, "the first call");
                Check.True(first.IsCanceled, "first call cancelled");
                rig.Await(rig.Api.PingAsync());
                Check.Equal(3, rig.Api.Add(1, 2), "later calls handshake fine");
            }
        );
    }

    // ---- streams ------------------------------------------------------------------------------

    private static void DefineStreams()
    {
        Add(
            "a stream completes and reports the optional member default for a legacy native",
            rig =>
            {
                var items = rig.Await(rig.Drain(rig.Api.CountAsync(4, 1)));
                Check.Sequence([1, 2, 3, 4], items.Select(i => i.Step), "steps");
                Check.True(items.All(i => i.Total == 4), "totals");
                Check.Sequence(
                    ["step 1", "", "step 3", ""],
                    items.Select(i => i.Message),
                    "messages"
                );
                Check.Equal(
                    0,
                    rig.Native.StreamCancels,
                    "natural completion is not a cancellation"
                );
                var again = rig.Await(rig.Drain(rig.Api.CountAsync(2, 1)));
                Check.Equal(2, again.Count, "a second stream works after the first");
            }
        );
        Add(
            "an empty stream completes",
            rig => Check.Equal(0, rig.Await(rig.Drain(rig.Api.CountAsync(0, 1))).Count, "items")
        );
        Add(
            "breaking out of a stream cancels the native producer",
            rig =>
            {
                async Task<int> TakeTwo()
                {
                    var taken = 0;
                    await foreach (var _ in rig.Api.CountAsync(1000, 5))
                        if (++taken == 2)
                            break;
                    return taken;
                }
                Check.Equal(2, rig.Await(TakeTwo()), "items before the break");
                rig.PumpUntil(() => rig.Native.StreamCancels == 1, "the native cancellation");
                var produced = rig.Native.Produced;
                rig.PumpFor(TimeSpan.FromMilliseconds(80));
                Check.Equal(produced, rig.Native.Produced, "the producer stopped");
                Check.Equal(
                    3,
                    rig.Await(rig.Drain(rig.Api.CountAsync(3, 1))).Count,
                    "a new consumer is accepted"
                );
            }
        );
        Add(
            "cancelling the token passed to the stream method throws OperationCanceledException",
            rig =>
            {
                using var cancellation = new CancellationTokenSource();
                async Task Consume()
                {
                    var seen = 0;
                    await foreach (var _ in rig.Api.CountAsync(1000, 5, cancellation.Token))
                        if (++seen == 2)
                            cancellation.Cancel();
                }
                var error = rig.Throws<OperationCanceledException>(Consume);
                Check.True(error is not null, "cancelled");
                rig.PumpUntil(() => rig.Native.StreamCancels == 1, "the native cancellation");
            }
        );
        Add(
            "WithCancellation on the returned enumerable cancels the stream",
            rig =>
            {
                using var cancellation = new CancellationTokenSource();
                async Task Consume()
                {
                    var seen = 0;
                    await foreach (
                        var _ in rig.Api.CountAsync(1000, 5).WithCancellation(cancellation.Token)
                    )
                        if (++seen == 2)
                            cancellation.Cancel();
                }
                rig.Throws<OperationCanceledException>(Consume);
                rig.PumpUntil(() => rig.Native.StreamCancels == 1, "the native cancellation");
            }
        );
        Add(
            "a stream started with a cancelled token never listens",
            rig =>
            {
                using var cancellation = new CancellationTokenSource();
                cancellation.Cancel();
                rig.Throws<OperationCanceledException>(async () =>
                {
                    await foreach (var _ in rig.Api.CountAsync(3, 1, cancellation.Token)) { }
                });
                rig.PumpFor(TimeSpan.FromMilliseconds(40));
                Check.Equal(0, rig.Native.Listens, "listens");
            }
        );
        Add(
            "a native error terminates the stream as the mapped typed exception",
            rig =>
            {
                var received = new List<int>();
                var error = rig.Throws<SampleNotFoundException>(
                    async () =>
                    {
                        await foreach (var item in rig.Api.FailingStreamAsync(2))
                            received.Add(item);
                    },
                    exact: true
                );
                Check.Sequence([0, 1], received, "items before the error");
                Check.Equal("stream failed after 2", error.Message, "message");
                Check.Equal(
                    3,
                    rig.Await(rig.Drain(rig.Api.CountAsync(3, 1))).Count,
                    "the channel recovers"
                );
            }
        );
        Add(
            "a stream method without declared errors (plain await foreach path) completes, breaks and cancels",
            rig =>
            {
                IPlainApi plain = new PlainApiClient(rig.Channels);
                Check.Equal(42, plain.Twice(21), "sync call on a contract without throws");
                Check.Sequence([0, 1, 2], rig.Await(rig.Drain(plain.TicksAsync(3))), "items");
                async Task<int> TakeOne()
                {
                    var taken = 0;
                    await foreach (var _ in plain.TicksAsync(1000))
                        if (++taken == 1)
                            break;
                    return taken;
                }
                Check.Equal(1, rig.Await(TakeOne()), "break");
                rig.PumpUntil(
                    () => rig.Native.StreamCancels == 1,
                    "the native cancellation after break"
                );
                using var cancellation = new CancellationTokenSource();
                async Task Consume(bool withCancellation)
                {
                    var seen = 0;
                    var source = withCancellation
                        ? plain.TicksAsync(1000).WithCancellation(cancellation.Token)
                        : plain
                            .TicksAsync(1000, cancellation.Token)
                            .WithCancellation(CancellationToken.None);
                    await foreach (var _ in source)
                        if (++seen == 3)
                            cancellation.Cancel();
                }
                rig.Throws<OperationCanceledException>(() => Consume(true));
                rig.PumpUntil(
                    () => rig.Native.StreamCancels == 2,
                    "the native cancellation after WithCancellation"
                );
                using var second = new CancellationTokenSource();
                async Task ConsumeToken()
                {
                    var seen = 0;
                    await foreach (var _ in plain.TicksAsync(1000, second.Token))
                        if (++seen == 3)
                            second.Cancel();
                }
                rig.Throws<OperationCanceledException>(ConsumeToken);
                rig.PumpUntil(
                    () => rig.Native.StreamCancels == 3,
                    "the native cancellation after a token argument"
                );
            }
        );
        Add(
            "a second concurrent consumer of a stream gets busy",
            rig =>
            {
                var first = rig.Api.CountAsync(1000, 5).GetAsyncEnumerator();
                Check.True(rig.Await(first.MoveNextAsync()), "first consumer receives an item");
                var busy = rig.Throws<NativeChannelException>(
                    async () =>
                    {
                        await foreach (var _ in rig.Api.CountAsync(3, 1)) { }
                    },
                    exact: true
                );
                Check.Equal("busy", busy.Code, "code");
                rig.Await(first.DisposeAsync());
                rig.PumpUntil(
                    () => rig.Native.StreamCancels == 1,
                    "the first consumer's cancellation"
                );
                Check.Equal(
                    2,
                    rig.Await(rig.Drain(rig.Api.CountAsync(2, 1))).Count,
                    "the stream is free again"
                );
            }
        );
    }

    // ---- callbacks (native calls C#) ---------------------------------------------------------

    private static void DefineCallbacks()
    {
        Add(
            "sync callback is serviced during a UI-thread sync call and runs on the UI thread",
            rig =>
            {
                var host = new TestHost(rig);
                using var registration = SampleHostCallback.Register(rig.Channels, host);
                Check.Equal(11, rig.Api.CallbackSum(5, 6), "sum");
                Check.Equal(
                    Environment.CurrentManagedThreadId,
                    host.AddThread,
                    "handler thread is the UI thread"
                );
            }
        );
        Add(
            "sync callback during a background-thread sync call",
            rig =>
            {
                var host = new TestHost(rig);
                using var registration = SampleHostCallback.Register(rig.Channels, host);
                Check.Equal(30, rig.Background(() => rig.Api.CallbackSum(10, 20)), "sum");
                Check.Equal(
                    Environment.CurrentManagedThreadId,
                    host.AddThread,
                    "handler thread is the UI thread"
                );
            }
        );
        Add(
            "sync callback is re-entrant: the handler can call back into the plugin",
            rig =>
            {
                var host = new TestHost(rig);
                using var registration = SampleHostCallback.Register(rig.Channels, host);
                // In-process native code runs on the UI thread, so a nested sync call is legal.
                host.Nested = () => rig.Api.Add(100, 1);
                Check.Equal(3, rig.Api.CallbackSum(1, 2), "outer sum");
                Check.Equal(101, host.NestedResult, "nested sync call from inside the callback");
            },
            only: TransportMode.InProcess
        );
        Add(
            "a C# exception in a sync callback becomes the error the native side sees",
            rig =>
            {
                var host = new TestHost(rig);
                using var registration = SampleHostCallback.Register(rig.Channels, host);
                host.AddFailure = new NativeChannelException("host.denied", "not allowed", "why");
                var denied = Check.Throws<NativeChannelException>(
                    () => rig.Api.CallbackSum(1, 2),
                    exact: true
                );
                Check.Equal("host.denied", denied.Code, "code");
                Check.Equal("not allowed", denied.Message, "message");
                Check.Equal("why", (string?)denied.Details, "details");
                host.AddFailure = new InvalidOperationException("kaput");
                var generic = Check.Throws<NativeChannelException>(
                    () => rig.Api.CallbackSum(1, 2),
                    exact: true
                );
                Check.Equal("exception", generic.Code, "code");
                Check.Equal("kaput", generic.Message, "message");
                Check.Equal(
                    typeof(InvalidOperationException).FullName,
                    (string?)generic.Details,
                    "details carry the type name"
                );
            }
        );
        Add(
            "async callback: native awaits the C# handler's result",
            rig =>
            {
                var host = new TestHost(rig);
                using var registration = SampleHostCallback.Register(rig.Channels, host);
                Check.Equal("hi!", rig.Await(rig.Api.CallbackRoundTripAsync("hi")), "decorated");
                Check.Equal(
                    Environment.CurrentManagedThreadId,
                    host.DecorateThread,
                    "async handler starts on the UI thread"
                );
            }
        );
        Add(
            "async callback error codes reach native code",
            rig =>
            {
                var host = new TestHost(rig);
                using var registration = SampleHostCallback.Register(rig.Channels, host);
                Check.Equal(
                    "host.code",
                    rig.Await(rig.Api.CallbackErrorAsync("host.code")),
                    "native error code"
                );
                Check.Equal(
                    "exception",
                    rig.Await(rig.Api.CallbackErrorAsync("plain")),
                    "generic exception code"
                );
            }
        );
        Add(
            "[Background] sync callback runs on the calling native thread, not the UI thread",
            rig =>
            {
                var host = new TestHost(rig);
                using var registration = SampleHostCallback.Register(rig.Channels, host);
                Check.Equal("background", rig.Await(rig.Api.CallbackThreadKindAsync()), "kind");
                Check.True(
                    host.ThreadKindThread != Environment.CurrentManagedThreadId,
                    "not the UI thread"
                );
            }
        );
        Add(
            "native cancels an async callback and the handler sees the cancellation",
            rig =>
            {
                var host = new TestHost(rig);
                using var registration = SampleHostCallback.Register(rig.Channels, host);
                var call = rig.Native.CallHostAsync(
                    SampleHostCallback.Contract,
                    "decorate",
                    Args(("text", "wait"))
                );
                rig.PumpUntil(() => host.Decorated.Count == 1, "the handler to start");
                call.Cancel();
                var result = rig.Await(call.Result);
                Check.Equal(2u, result.Status, "cancelled status");
                Check.True(host.SawCancellation, "handler token cancelled");
            }
        );
        Add(
            "a native cancel posted right behind the invoke still reaches the handler",
            rig =>
            {
                var host = new TestHost(rig);
                using var registration = SampleHostCallback.Register(rig.Channels, host);
                HostCallHandle? call = null;
                rig.Native.RunOnNative(() =>
                {
                    call = rig.Native.CallHostAsync(
                        SampleHostCallback.Contract,
                        "decorate",
                        Args(("text", "wait"))
                    );
                    call.Cancel();
                });
                var result = rig.Await(call!.Result);
                Check.Equal(2u, result.Status, "cancelled status");
                Check.True(host.SawCancellation, "handler token was cancelled");
            }
        );
        Add(
            "async callback with value-type DTO arguments and results",
            rig =>
            {
                var host = new TestHost(rig);
                using var registration = SampleHostCallback.Register(rig.Channels, host);
                var call = rig.Native.CallHostAsync(
                    SampleHostCallback.Contract,
                    "midpoint",
                    Args(("a", Args(("x", 0.0), ("y", 2.0))), ("b", Args(("x", 4.0), ("y", 6.0))))
                );
                var result = rig.Await(call.Result);
                Check.Equal(0u, result.Status, "status");
                var map = (Dictionary<string, object?>)result.Value!;
                Check.Equal(2.0, (double)map["x"]!, "x");
                Check.Equal(4.0, (double)map["y"]!, "y");
            }
        );
        Add(
            "callback requests are validated: hash, method, arguments and missing handler",
            rig =>
            {
                var missing = rig.Native.CallHostAsync(
                    SampleHostCallback.Contract,
                    "decorate",
                    Args(("text", "x"))
                );
                Check.Equal("missing_callback", rig.Await(missing.Result).Code, "no handler yet");
                var host = new TestHost(rig);
                using var registration = SampleHostCallback.Register(rig.Channels, host);
                var wrongHash = rig.Native.CallHostAsync(
                    SampleHostCallback.Contract,
                    "decorate",
                    Args(("text", "x")),
                    hash: "ffffffffffffffff"
                );
                var wrong = rig.Await(wrongHash.Result);
                Check.Equal("contract_mismatch", wrong.Code, "hash");
                Check.Contains(wrong.Message!, "ffffffffffffffff", "message names the native hash");
                Check.Contains(
                    wrong.Message!,
                    SampleHostCallback.Contract.Hash,
                    "message names the C# hash"
                );
                Check.Equal(
                    "not_implemented",
                    rig.Await(
                        rig.Native.CallHostAsync(SampleHostCallback.Contract, "nope", Args()).Result
                    ).Code,
                    "method"
                );
                var noArgument = rig.Await(
                    rig.Native.CallHostAsync(SampleHostCallback.Contract, "decorate", Args()).Result
                );
                Check.Equal("invalid_data", noArgument.Code, "missing required argument");
                var sync = rig.HostSync(
                    SampleHostCallback.Contract,
                    "decorate",
                    Args(("text", "x"))
                );
                Check.Equal("sync_unsupported", sync.Code, "async method called synchronously");
                var badType = rig.HostSync(
                    SampleHostCallback.Contract,
                    "add",
                    Args(("a", "one"), ("b", 2L))
                );
                Check.Equal("invalid_data", badType.Code, "wrong argument type");
                Check.Contains(badType.Message!, "add.a", "path names the argument");
            }
        );
        Add(
            "SampleHostCallback.Register rejects duplicates and unregisters on dispose",
            rig =>
            {
                var host = new TestHost(rig);
                var registration = SampleHostCallback.Register(rig.Channels, host);
                Check.Throws<InvalidOperationException>(() =>
                    SampleHostCallback.Register(rig.Channels, new TestHost(rig))
                );
                Check.Equal(3, rig.Api.CallbackSum(1, 2), "registered");
                registration.Dispose();
                registration.Dispose();
                var gone = Check.Throws<NativeChannelException>(
                    () => rig.Api.CallbackSum(1, 2),
                    exact: true
                );
                Check.Equal("missing_callback", gone.Code, "unregistered");
                using var again = SampleHostCallback.Register(rig.Channels, new TestHost(rig));
                Check.Equal(5, rig.Api.CallbackSum(2, 3), "registered again");
                Check.Throws<ArgumentNullException>(() =>
                    SampleHostCallback.Register(rig.Channels, null!)
                );
            }
        );
        Add(
            "optional callback parameters and record members take their declared defaults",
            rig =>
            {
                var host = new OptionalHost();
                using var registration = OptionalHostCallback.Register(rig.Channels, host);
                // Native omits every optional argument.
                var minimal = rig.HostSync(
                    OptionalHostCallback.Contract,
                    "greet",
                    Args(("name", "Ada"))
                );
                Check.Equal(0u, minimal.Status, "status " + minimal.Message);
                Check.Equal("hello Ada x- shade=1", (string?)minimal.Value, "defaults");
                var partial = rig.HostSync(
                    OptionalHostCallback.Contract,
                    "greet",
                    Args(("name", "Bo"), ("times", 3L), ("greeting", "hey"))
                );
                Check.Equal("hey Bo x3 shade=1", (string?)partial.Value, "partial");
                var explicitNull = rig.HostSync(
                    OptionalHostCallback.Contract,
                    "greet",
                    Args(("name", "Cy"), ("times", null), ("shade", 0L))
                );
                Check.Equal(
                    "hello Cy x- shade=0",
                    (string?)explicitNull.Value,
                    "explicit null and enum"
                );
                // A legacy native sends an empty record, and a newer one adds an unknown member.
                var legacy = rig.HostSync(
                    OptionalHostCallback.Contract,
                    "configure",
                    Args(("settings", Args()))
                );
                Check.Equal("3/auto/-", (string?)legacy.Value, "record defaults");
                var newer = rig.HostSync(
                    OptionalHostCallback.Contract,
                    "configure",
                    Args(("settings", Args(("size", 9L), ("flag", true), ("future", "ignored"))))
                );
                Check.Equal(
                    "9/auto/True",
                    (string?)newer.Value,
                    "unknown record members are ignored"
                );
                var async = rig.Native.CallHostAsync(
                    OptionalHostCallback.Contract,
                    "greetLater",
                    Args(("name", "Di"))
                );
                Check.Equal("hi Di", (string?)rig.Await(async.Result).Value, "async default");
            }
        );
    }

    private sealed class OptionalHost : IOptionalHost
    {
        public string Greet(
            string name,
            string greeting = "hello",
            int? times = null,
            Shade shade = Shade.Dark
        ) => $"{greeting} {name} x{(times?.ToString() ?? "-")} shade={(int)shade}";

        public Task<string> GreetAsync(
            string name,
            string greeting = "hi",
            CancellationToken cancellationToken = default
        ) => Task.FromResult($"{greeting} {name}");

        public string Configure(Settings settings) =>
            $"{settings.Size}/{settings.Mode}/{(settings.Flag?.ToString() ?? "-")}";
    }

    // ---- contract identity -------------------------------------------------------------------

    private static void DefineContractIdentity()
    {
        Add(
            "a hash mismatch names both sides on a sync call and stays failed",
            rig =>
            {
                var error = Check.Throws<NativeContractMismatchException>(() => rig.Api.Add(1, 2));
                AssertMismatch(error, 1, "ffffffffffffffff");
                Check.Throws<NativeContractMismatchException>(() => rig.Api.Add(1, 2));
                Check.Equal(1, rig.Native.MetaCalls, "the failed handshake is cached");
            },
            native => native.NativeHash = "ffffffffffffffff"
        );
        Add(
            "a version mismatch names both sides on an async call and a stream",
            rig =>
            {
                var error = rig.Throws<NativeContractMismatchException>(() => rig.Api.PingAsync());
                AssertMismatch(error, 2, SampleApiRegistration.Contract.Hash);
                rig.Throws<NativeContractMismatchException>(async () =>
                {
                    await foreach (var _ in rig.Api.CountAsync(2, 1)) { }
                });
                Check.True(!rig.Native.Calls.Contains("ping"), "no call reached the native side");
            },
            native => native.NativeVersion = 2
        );
        Add(
            "a legacy native side without the meta channel is called unverified",
            rig =>
            {
                Check.Equal(3, rig.Api.Add(1, 2), "sync");
                rig.Await(rig.Api.PingAsync());
                Check.Equal(2, rig.Await(rig.Drain(rig.Api.CountAsync(2, 1))).Count, "stream");
            },
            native => native.ServeMeta = false
        );
        Add(
            "the handshake happens once for many calls",
            rig =>
            {
                rig.Api.Add(1, 1);
                rig.Await(rig.Api.PingAsync());
                Check.Equal(7, rig.Api.Add(3, 4), "add");
                Check.Equal(1, rig.Native.MetaCalls, "describe requests");
                var second = new SampleApiClient(rig.Channels);
                Check.Equal(2, second.Add(1, 1), "another client of the same session");
                Check.Equal(1, rig.Native.MetaCalls, "the verified contract is shared per session");
            }
        );
        Add(
            "the generated contract identity is the one the lock lists",
            rig =>
            {
                Check.Equal(
                    "dotnative.contract-sample",
                    SampleApiRegistration.Contract.Name,
                    "name"
                );
                Check.Equal(1u, SampleApiRegistration.Contract.Version, "version");
                Check.Equal(
                    SampleApiRegistration.Contract.Id,
                    NamedChannels.GetId("dotnative.contract-sample", 1),
                    "channel id"
                );
                var lockFile = File.ReadAllText(
                    Path.Combine(
                        Check.RepositoryRoot,
                        "tests",
                        "DotNative.Contracts.IntegrationTests",
                        "dotnative",
                        "contracts.lock"
                    )
                );
                Check.Contains(
                    lockFile,
                    $"contract {SampleApiRegistration.Contract.Name} v1 {SampleApiRegistration.Contract.Hash}",
                    "lock"
                );
                Check.Contains(
                    lockFile,
                    $"contract {SampleHostCallback.Contract.Name} v1 {SampleHostCallback.Contract.Hash}",
                    "lock"
                );
                Check.Contains(
                    lockFile,
                    $"contract {OptionalHostCallback.Contract.Name} v1 {OptionalHostCallback.Contract.Hash}",
                    "lock"
                );
            }
        );
    }

    private static void AssertMismatch(
        NativeContractMismatchException error,
        uint nativeVersion,
        string nativeHash
    )
    {
        Check.Equal("contract_mismatch", error.Code, "code");
        Check.Equal(SampleApiRegistration.Contract.Hash, error.ExpectedHash, "expected hash");
        Check.Equal(nativeHash, error.ActualHash, "actual hash");
        Check.Equal((uint?)nativeVersion, error.ActualVersion, "actual version");
        Check.Contains(error.Message, "dotnative.contract-sample", "channel");
        Check.Contains(
            error.Message,
            $"C# contract is v1 (hash {SampleApiRegistration.Contract.Hash})",
            "C# side"
        );
        Check.Contains(
            error.Message,
            $"native implementation is v{nativeVersion} (hash {nativeHash})",
            "native side"
        );
        Check.Contains(error.Message, "dotnative plugin generate", "remedy");
    }
}
