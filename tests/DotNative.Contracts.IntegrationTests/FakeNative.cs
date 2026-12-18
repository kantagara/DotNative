using System.Buffers.Binary;
using System.Collections.Concurrent;
using DotNative;
using DotNative.ContractSample;
using DotNative.ContractTests;
using DotNative.Plugins;

/// <summary>How replies and native-initiated calls reach the C# session.</summary>
internal enum TransportMode
{
    /// <summary>
    /// Release build style: native handlers run inline on the calling (UI) thread, replies are
    /// queued and pumped on the UI thread (<c>TryPumpReplies</c> returns true), host calls are
    /// polled (async) or run inline (sync).
    /// </summary>
    InProcess,

    /// <summary>
    /// Preview style: a separate native "main" thread runs the handlers, replies arrive from that
    /// thread, and sync host calls cross over through <c>AcceptSyncHostCall</c>.
    /// </summary>
    Remote,
}

/// <summary>A UI dispatcher whose queue the test thread (the UI thread) pumps.</summary>
internal sealed class PumpingDispatcher : IUiDispatcher
{
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private readonly ConcurrentQueue<Action> _queue = new();

    public bool CheckAccess() => Environment.CurrentManagedThreadId == _thread;

    public void Post(Action action) => _queue.Enqueue(action);

    public int Pump()
    {
        var count = 0;
        while (_queue.TryDequeue(out var action))
        {
            action();
            count++;
        }
        return count;
    }
}

internal readonly record struct HostResult(uint Status, object? Value)
{
    public string? Code =>
        (Value as Dictionary<string, object?>)?.GetValueOrDefault("code") as string;

    public string? Message =>
        (Value as Dictionary<string, object?>)?.GetValueOrDefault("message") as string;

    public object? Details => (Value as Dictionary<string, object?>)?.GetValueOrDefault("details");
}

/// <summary>An in-flight native-to-C# async call.</summary>
internal sealed class HostCallHandle(FakeNative owner, long id, uint channel)
{
    internal readonly TaskCompletionSource<HostResult> Completion = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );

    public Task<HostResult> Result => Completion.Task;

    /// <summary>Native cancels the call (host request kind 2).</summary>
    public void Cancel() => owner.SendHostRequest(id, channel, 2, []);
}

/// <summary>
/// A C# implementation of the native side of the reference contract (design section 12) that
/// speaks the real wire protocol: requests decoded with <see cref="PluginCodec"/>, the
/// <c>#contract</c> meta channel, event channels for streams, cancellation hooks, kind-4 replies
/// to native-to-C# calls and sync host calls through <c>InvokeHostInline</c> or
/// <c>AcceptSyncHostCall</c>.
/// </summary>
internal sealed class FakeNative : IPluginTransport, IDisposable
{
    private static readonly ChannelId Sample = SampleApiRegistration.Contract.Id;
    private static readonly ChannelId Meta = NamedChannels.GetId(
        SampleApiRegistration.Contract.Name + "#contract",
        1
    );
    private static readonly ChannelId Count = NamedChannels.GetId(
        SampleApiRegistration.Contract.Name + "#count",
        1
    );
    private static readonly ChannelId Failing = NamedChannels.GetId(
        SampleApiRegistration.Contract.Name + "#failingStream",
        1
    );
    private static readonly ChannelId Plain = PlainApiRegistration.Contract.Id;
    private static readonly ChannelId Ticks = NamedChannels.GetId(
        PlainApiRegistration.Contract.Name + "#ticks",
        1
    );
    private static long _hostIds;

    private readonly PumpingDispatcher _ui;
    private readonly ConcurrentQueue<byte[]> _replies = new();
    private readonly ConcurrentQueue<byte[]> _hostRequests = new();
    private readonly ConcurrentDictionary<long, Action> _cancelHooks = new();
    private readonly ConcurrentDictionary<long, HostCallHandle> _hostCalls = new();
    private readonly BlockingCollection<Action> _work = new();
    private readonly Thread? _main;
    private readonly object _gate = new();
    private readonly Dictionary<uint, Subscription> _subscriptions = new();
    private PlatformChannels? _channels;
    private int _pendingDelays;
    private int _streamCancels;
    private int _listens;
    private int _metaCalls;
    private int _produced;
    private volatile bool _delayCancelled;

    public FakeNative(TransportMode mode, PumpingDispatcher ui)
    {
        Mode = mode;
        _ui = ui;
        if (mode == TransportMode.Remote)
        {
            _main = new Thread(RunMain) { IsBackground = true, Name = "fake-native-main" };
            _main.Start();
        }
    }

    public TransportMode Mode { get; }

    /// <summary>False simulates a hand-written native plugin without the generated meta channel.</summary>
    public bool ServeMeta { get; set; } = true;

    public uint NativeVersion { get; set; } = SampleApiRegistration.Contract.Version;

    public string NativeHash { get; set; } = SampleApiRegistration.Contract.Hash;

    public ConcurrentQueue<string> Calls { get; } = new();

    /// <summary>Parameter names of the last <c>describe</c> request (what the C# client sent).</summary>
    public volatile string[] LastDescribeKeys = [];

    public bool DelayCancelled => _delayCancelled;

    public int PendingDelays => Volatile.Read(ref _pendingDelays);

    public int StreamCancels => Volatile.Read(ref _streamCancels);

    public int MetaCalls => Volatile.Read(ref _metaCalls);

    public int Listens => Volatile.Read(ref _listens);

    public int Produced => Volatile.Read(ref _produced);

    public ConcurrentQueue<Exception> Faults { get; } = new();

    /// <summary>True on the thread the platform would call its UI thread.</summary>
    public bool IsMain =>
        Mode == TransportMode.InProcess
            ? _ui.CheckAccess()
            : Environment.CurrentManagedThreadId == _main!.ManagedThreadId;

    // ---- transport ---------------------------------------------------------------------------

    void IPluginTransport.Attach(PlatformChannels channels) => _channels = channels;

    void IPluginTransport.Detach(PlatformChannels channels) { }

    public void SendPlugin(ReadOnlySpan<byte> message)
    {
        var copy = message.ToArray();
        if (Mode == TransportMode.InProcess)
            Handle(copy);
        else
            _work.Add(() => Handle(copy));
    }

    public bool TryPumpReplies(PlatformChannels channels)
    {
        while (_replies.TryDequeue(out var reply))
            channels.AcceptReply(reply);
        return Mode == TransportMode.InProcess;
    }

    /// <summary>In-process: delivers queued async host requests on the UI thread (dotnative_poll_host).</summary>
    public void PumpHostRequests(PlatformChannels channels)
    {
        while (_hostRequests.TryDequeue(out var request))
            channels.AcceptHostCall(request);
    }

    private void RunMain()
    {
        foreach (var work in _work.GetConsumingEnumerable())
        {
            try
            {
                work();
            }
            catch (Exception error)
            {
                Faults.Enqueue(error);
            }
        }
    }

    public void Dispose()
    {
        _work.CompleteAdding();
        _main?.Join(TimeSpan.FromSeconds(5));
        foreach (var hook in _cancelHooks.Values)
            hook();
    }

    /// <summary>
    /// Runs <paramref name="action"/> as native code would: inline on the UI thread in-process,
    /// on the native main thread (and waits for it) in a remote session.
    /// </summary>
    public void RunOnNative(Action action)
    {
        if (Mode == TransportMode.InProcess)
        {
            action();
            return;
        }
        using var done = new ManualResetEventSlim(false);
        Exception? failure = null;
        _work.Add(() =>
        {
            try
            {
                action();
            }
            catch (Exception error)
            {
                failure = error;
            }
            finally
            {
                done.Set();
            }
        });
        if (!done.Wait(TimeSpan.FromSeconds(10)))
            throw new TimeoutException("The native thread did not run the action.");
        if (failure is not null)
            throw new Exception("The native action failed.", failure);
    }

    /// <summary>Runs on the native main thread (UI thread in-process).</summary>
    private void RunOnMain(Action action)
    {
        if (Mode == TransportMode.InProcess)
            _ui.Post(action);
        else
            _work.Add(action);
    }

    // ---- replies -----------------------------------------------------------------------------

    private void Reply(long id, uint status, object? value)
    {
        var payload = PluginCodec.Encode(value);
        var bytes = new byte[12 + payload.Length];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, id);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), status);
        payload.CopyTo(bytes, 12);
        if (Mode == TransportMode.InProcess)
            _replies.Enqueue(bytes);
        else
            _channels!.AcceptReply(bytes);
    }

    private void Ok(long id, object? value) => Reply(id, 0, value);

    private void Fail(long id, string code, string message, object? details = null)
    {
        var map = new Dictionary<string, object?> { ["code"] = code, ["message"] = message };
        if (details is not null)
            map["details"] = details;
        Reply(id, 1, map);
    }

    // ---- request dispatch --------------------------------------------------------------------

    private void Handle(byte[] message)
    {
        var id = BinaryPrimitives.ReadInt64LittleEndian(message);
        var channel = BinaryPrimitives.ReadUInt32LittleEndian(message.AsSpan(8));
        var kind = BinaryPrimitives.ReadUInt32LittleEndian(message.AsSpan(12));
        switch (kind)
        {
            case 4:
                OnHostReply(
                    id,
                    BinaryPrimitives.ReadUInt32LittleEndian(message.AsSpan(16)),
                    PluginCodec.Decode(message.AsSpan(20))
                );
                return;
            case 2:
                if (_cancelHooks.TryRemove(id, out var hook))
                    hook();
                return;
            case 1:
                break;
            default:
                return;
        }
        var call = (Dictionary<string, object?>)PluginCodec.Decode(message.AsSpan(16))!;
        var method = (string)call["method"]!;
        var arguments = call["arguments"] as Dictionary<string, object?> ?? new();
        try
        {
            if (channel == Meta.Value)
                DescribeContract(id);
            else if (channel == Sample.Value)
                Dispatch(id, method, arguments);
            else if (channel == Plain.Value && method == "twice")
                Ok(id, (long)arguments["value"]! * 2);
            else if (channel == Count.Value || channel == Failing.Value || channel == Ticks.Value)
                Stream(id, channel, method, arguments);
            else
                Fail(id, "missing_plugin", $"No native plugin handles channel {channel}.");
        }
        catch (Exception error)
        {
            Fail(id, "native_error", error.Message);
        }
    }

    private void DescribeContract(long id)
    {
        Interlocked.Increment(ref _metaCalls);
        if (!ServeMeta)
        {
            Fail(id, "missing_plugin", "No native plugin handles the contract meta channel.");
            return;
        }
        Ok(
            id,
            new Dictionary<string, object?>
            {
                ["version"] = (long)NativeVersion,
                ["hash"] = NativeHash,
                ["generator"] = 1L,
            }
        );
    }

    private void Dispatch(long id, string method, Dictionary<string, object?> args)
    {
        Calls.Enqueue(method);
        switch (method)
        {
            case "add":
                Ok(id, (long)args["a"]! + (long)args["b"]!);
                break;
            case "reset":
                _delayCancelled = false;
                Ok(id, null);
                break;
            case "describe":
            {
                LastDescribeKeys = args.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
                var point = (Dictionary<string, object?>)args["point"]!;
                var shade = args.TryGetValue("shade", out var s) ? (long)s! : (long)Shade.Dark;
                var precision = args.TryGetValue("precision", out var p) ? (long?)p : null;
                var prefix = args.TryGetValue("prefix", out var f) ? (string)f! : "p";
                Ok(
                    id,
                    $"{prefix}:{Number(point["x"])}:{Number(point["y"])}:{shade}:{precision?.ToString() ?? "-"}"
                );
                break;
            }
            case "echoScalars":
            case "echoNullables":
            case "echoCollections":
            case "roundTripScalars":
            case "roundTripCollections":
                Ok(id, args["value"]);
                break;
            case "threadName":
                Ok(id, IsMain ? "main" : "background");
                break;
            case "failSync":
                Fail(id, (string)args["code"]!, "sync failure: " + (string)args["code"]!, "detail");
                break;
            case "callbackSum":
            {
                var result = CallHostSync(
                    SampleHostCallback.Contract,
                    "add",
                    new() { ["a"] = args["a"], ["b"] = args["b"] }
                );
                Forward(id, result);
                break;
            }
            case "ping":
                Ok(id, null);
                break;
            case "delay":
                Delay(id, (long)args["milliseconds"]!);
                break;
            case "wasCancelled":
                Ok(id, _delayCancelled);
                break;
            case "backgroundThreadName":
                _ = Task.Run(() => Ok(id, IsMain ? "main" : "background"));
                break;
            case "fail":
                Fail(id, (string)args["code"]!, (string)args["message"]!);
                break;
            case "callbackRoundTrip":
                CallHostAsync(
                    SampleHostCallback.Contract,
                    "decorate",
                    new() { ["text"] = args["text"] }
                )
                    .Result.ContinueWith(t => Forward(id, t.Result), TaskScheduler.Default);
                break;
            case "callbackError":
                CallHostAsync(
                    SampleHostCallback.Contract,
                    "fail",
                    new() { ["code"] = args["code"] }
                )
                    .Result.ContinueWith(
                        t =>
                            Ok(
                                id,
                                t.Result.Status switch
                                {
                                    1 => t.Result.Code,
                                    2 => "cancelled",
                                    _ => "none",
                                }
                            ),
                        TaskScheduler.Default
                    );
                break;
            case "callbackThreadKind":
                _ = Task.Run(() =>
                    Forward(id, CallHostSync(SampleHostCallback.Contract, "threadKind", new()))
                );
                break;
            default:
                Fail(id, "not_implemented", $"Unknown method '{method}'.");
                break;
        }
    }

    private static string Number(object? value) =>
        System
            .Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture)
            .ToString("R", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Answers a call with the outcome of a host call, as the generated native glue does.</summary>
    private void Forward(long id, HostResult result)
    {
        switch (result.Status)
        {
            case 0:
                Ok(id, result.Value);
                break;
            case 2:
                Reply(id, 2, null);
                break;
            default:
                Fail(
                    id,
                    result.Code ?? "host_error",
                    result.Message ?? "host call failed",
                    result.Details
                );
                break;
        }
    }

    private void Delay(long id, long milliseconds)
    {
        if (milliseconds < 0)
        {
            Fail(id, "sample.not_found", "A delay cannot be negative.");
            return;
        }
        _delayCancelled = false;
        var cancellation = new CancellationTokenSource();
        Interlocked.Increment(ref _pendingDelays);
        _cancelHooks[id] = () =>
        {
            _delayCancelled = true;
            cancellation.Cancel();
        };
        _ = Task.Delay(TimeSpan.FromMilliseconds(milliseconds), cancellation.Token)
            .ContinueWith(
                task =>
                {
                    Interlocked.Decrement(ref _pendingDelays);
                    _cancelHooks.TryRemove(id, out _);
                    cancellation.Dispose();
                    if (!task.IsCanceled)
                        Ok(id, milliseconds);
                },
                TaskScheduler.Default
            );
    }

    // ---- event channels (streams) ------------------------------------------------------------

    private sealed class Subscription(Dictionary<string, object?> arguments)
    {
        public Dictionary<string, object?> Arguments { get; } = arguments;
        public long PendingNext;
        public int Index;
        public bool Active = true;
    }

    private void Stream(long id, uint channel, string method, Dictionary<string, object?> args)
    {
        switch (method)
        {
            case "listen":
                lock (_gate)
                {
                    if (_subscriptions.TryGetValue(channel, out var existing) && existing.Active)
                    {
                        Fail(id, "busy", "The stream already has a subscriber.");
                        return;
                    }
                    _subscriptions[channel] = new Subscription(args);
                }
                Interlocked.Increment(ref _listens);
                Ok(id, null);
                break;
            case "next":
            {
                Subscription? subscription;
                lock (_gate)
                    subscription = _subscriptions.GetValueOrDefault(channel);
                if (subscription is not { Active: true })
                {
                    Fail(id, "not_listening", "No active subscription.");
                    return;
                }
                subscription.PendingNext = id;
                _cancelHooks[id] = () =>
                {
                    if (subscription.PendingNext == id)
                        subscription.PendingNext = 0;
                };
                Produce(id, channel, subscription);
                break;
            }
            case "cancel":
                lock (_gate)
                {
                    if (
                        _subscriptions.TryGetValue(channel, out var subscription)
                        && subscription.Active
                    )
                    {
                        subscription.Active = false;
                        subscription.PendingNext = 0;
                        Interlocked.Increment(ref _streamCancels);
                    }
                }
                Ok(id, null);
                break;
            default:
                Fail(id, "not_implemented", $"Unknown event method '{method}'.");
                break;
        }
    }

    private void Produce(long id, uint channel, Subscription subscription)
    {
        var index = subscription.Index;
        long total;
        TimeSpan interval;
        if (channel == Count.Value)
        {
            total = (long)subscription.Arguments["total"]!;
            interval = TimeSpan.FromMilliseconds(
                (long)subscription.Arguments["intervalMilliseconds"]!
            );
        }
        else if (channel == Ticks.Value)
        {
            total = (long)subscription.Arguments["count"]!;
            interval = TimeSpan.Zero;
        }
        else
        {
            total = (long)subscription.Arguments["failAfter"]!;
            interval = TimeSpan.Zero;
        }
        _ = Task.Run(async () =>
        {
            if (interval > TimeSpan.Zero)
                await Task.Delay(interval).ConfigureAwait(false);
            else
                await Task.Yield();
            Dictionary<string, object?> envelope;
            lock (_gate)
            {
                if (!subscription.Active || subscription.PendingNext != id)
                    return; // Cancelled while the producer was working: nothing is delivered.
                subscription.PendingNext = 0;
                subscription.Index = index + 1;
                if (index >= total)
                {
                    subscription.Active = false;
                    envelope =
                        channel != Failing.Value
                            ? new() { ["event"] = "end" }
                            : new()
                            {
                                ["event"] = "error",
                                ["code"] = "sample.not_found",
                                ["message"] = $"stream failed after {total}",
                            };
                }
                else
                {
                    Interlocked.Increment(ref _produced);
                    object value = index;
                    if (channel == Count.Value)
                    {
                        // Odd steps carry a message; even steps omit the optional member (legacy native).
                        var progress = new Dictionary<string, object?>
                        {
                            ["step"] = (long)index + 1,
                            ["total"] = total,
                        };
                        if ((index + 1) % 2 == 1)
                            progress["msg"] = "step " + (index + 1);
                        value = progress;
                    }
                    else
                        value = (long)index;
                    envelope = new() { ["event"] = "data", ["value"] = value };
                }
            }
            _cancelHooks.TryRemove(id, out _);
            Ok(id, envelope);
        });
    }

    // ---- native-to-C# calls ------------------------------------------------------------------

    private byte[] HostPacket(long id, uint channel, uint kind, byte[] payload)
    {
        var bytes = new byte[16 + payload.Length];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, id);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), channel);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), kind);
        payload.CopyTo(bytes, 16);
        return bytes;
    }

    private byte[] HostRequest(
        long id,
        NativeContract contract,
        string method,
        Dictionary<string, object?> arguments,
        string? hash
    )
    {
        var map = new Dictionary<string, object?>
        {
            ["method"] = method,
            ["arguments"] = arguments,
            ["hash"] = hash ?? contract.Hash,
        };
        return HostPacket(id, contract.Id.Value, 1, PluginCodec.Encode(map));
    }

    internal void SendHostRequest(long id, uint channel, uint kind, byte[] payload)
    {
        var bytes = HostPacket(id, channel, kind, payload);
        if (Mode == TransportMode.InProcess)
            _hostRequests.Enqueue(bytes);
        else
            _channels!.AcceptHostCall(bytes);
    }

    /// <summary>Native posts an async call (dotnative_host_post); the reply arrives as kind 4.</summary>
    public HostCallHandle CallHostAsync(
        NativeContract contract,
        string method,
        Dictionary<string, object?> arguments,
        string? hash = null
    )
    {
        var id = Interlocked.Increment(ref _hostIds);
        var handle = new HostCallHandle(this, id, contract.Id.Value);
        _hostCalls[id] = handle;
        var bytes = HostRequest(id, contract, method, arguments, hash);
        if (Mode == TransportMode.InProcess)
            _hostRequests.Enqueue(bytes);
        else
            _channels!.AcceptHostCall(bytes);
        return handle;
    }

    private void OnHostReply(long id, uint status, object? value)
    {
        if (_hostCalls.TryRemove(id, out var handle))
            handle.Completion.TrySetResult(new HostResult(status, value));
    }

    /// <summary>
    /// Native performs a sync call (dotnative_host_invoke): inline in-process, through
    /// <c>AcceptSyncHostCall</c> and a blocking wait in a remote session.
    /// </summary>
    public HostResult CallHostSync(
        NativeContract contract,
        string method,
        Dictionary<string, object?> arguments,
        string? hash = null
    )
    {
        var id = Interlocked.Increment(ref _hostIds);
        var request = HostRequest(id, contract, method, arguments, hash);
        byte[] reply;
        if (Mode == TransportMode.InProcess)
            reply = _channels!.InvokeHostInline(request);
        else
        {
            byte[]? received = null;
            using var done = new ManualResetEventSlim(false);
            _channels!.AcceptSyncHostCall(
                request,
                bytes =>
                {
                    received = bytes;
                    done.Set();
                }
            );
            if (!done.Wait(TimeSpan.FromSeconds(8)))
                return new HostResult(3, null);
            reply = received!;
        }
        if (BinaryPrimitives.ReadInt64LittleEndian(reply) != id)
            throw new InvalidDataException("The host reply carries another call id.");
        return new HostResult(
            BinaryPrimitives.ReadUInt32LittleEndian(reply.AsSpan(8)),
            PluginCodec.Decode(reply.AsSpan(12))
        );
    }
}
