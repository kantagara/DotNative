using System.Buffers.Binary;
using System.Collections.Concurrent;

namespace DotNative.Plugins;

// Native-to-C# calls (design 4.4). Request: [call id u64][channel u32][kind u32][payload].
// Sync reply: [call id u64][status u32][value]. Async reply is sent as a kind-4 plugin
// packet: [call id u64][channel u32][4][status u32][value].
public sealed partial class PlatformChannels
{
    private readonly ConcurrentDictionary<uint, HostRegistration> _hostHandlers = new();
    private readonly ConcurrentDictionary<long, CancellationTokenSource> _hostCalls = new();
    private readonly ConcurrentQueue<(byte[] Request, Action<byte[]> Reply)> _syncHostCalls = new();

    internal IDisposable RegisterHost(NativeCallbackHandler handler)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var channel = handler.Contract.Id.Value;
        var registration = new HostRegistration(this, channel, handler);
        if (!_hostHandlers.TryAdd(channel, registration))
            throw new InvalidOperationException(
                $"A native callback handler for '{handler.Contract.Name}' v{handler.Contract.Version} is already registered."
            );
        if (Volatile.Read(ref _disposed) != 0)
        {
            registration.Dispose();
            throw new ObjectDisposedException(nameof(PlatformChannels));
        }
        return registration;
    }

    private sealed class HostRegistration(
        PlatformChannels owner,
        uint channel,
        NativeCallbackHandler handler
    ) : IDisposable
    {
        private PlatformChannels? _owner = owner;
        private NativeCallbackHandler? _handler = handler;
        public NativeCallbackHandler? Handler => Volatile.Read(ref _handler);

        public void Dispose()
        {
            Volatile.Write(ref _handler, null);
            Interlocked
                .Exchange(ref _owner, null)
                ?._hostHandlers.TryRemove(new KeyValuePair<uint, HostRegistration>(channel, this));
        }
    }

    private void DisposeHost(List<Exception> errors)
    {
        foreach (var registration in _hostHandlers.Values)
            registration.Dispose();
        DrainSyncHostCalls();
        foreach (var call in _hostCalls.Values)
        {
            try
            {
                call.Cancel();
            }
            catch (ObjectDisposedException) { }
            catch (Exception error)
            {
                errors.Add(error);
            }
        }
        SignalUiWaiter();
    }

    private readonly struct HostRequest(long id, uint channel, uint kind, byte[] payload)
    {
        public long Id { get; } = id;
        public uint Channel { get; } = channel;
        public uint Kind { get; } = kind;
        public byte[] Payload { get; } = payload;
    }

    private sealed class HostCall(
        HostRequest request,
        NativeCallbackHandler handler,
        string method,
        IReadOnlyDictionary<string, object?> arguments,
        NativeCallbackKind kind
    )
    {
        public HostRequest Request { get; } = request;
        public NativeCallbackHandler Handler { get; } = handler;
        public string Method { get; } = method;
        public IReadOnlyDictionary<string, object?> Arguments { get; } = arguments;
        public NativeCallbackKind Kind { get; } = kind;
    }

    private static HostRequest ParseHostRequest(ReadOnlySpan<byte> message)
    {
        if (message.Length < 16 || message.Length > PluginCodec.MaximumBytes + 16)
            throw new InvalidDataException("Invalid host request size.");
        var id = BinaryPrimitives.ReadInt64LittleEndian(message);
        if (id <= 0)
            throw new InvalidDataException("Invalid host request header.");
        return new(
            id,
            BinaryPrimitives.ReadUInt32LittleEndian(message[8..]),
            BinaryPrimitives.ReadUInt32LittleEndian(message[12..]),
            message[16..].ToArray()
        );
    }

    private HostCall Prepare(HostRequest request)
    {
        if (
            !_hostHandlers.TryGetValue(request.Channel, out var registration)
            || registration.Handler is not { } handler
        )
            throw new NativeChannelException(
                "missing_callback",
                $"No native callback handler is registered for channel {request.Channel}."
            );
        Dictionary<string, object?> fields;
        try
        {
            fields =
                PluginCodec.Decode(request.Payload) as Dictionary<string, object?>
                ?? throw new InvalidDataException("The request is not a map.");
        }
        catch (Exception error)
            when (error
                    is InvalidDataException
                        or System.Text.DecoderFallbackException
                        or EndOfStreamException
            )
        {
            throw new NativeChannelException(
                "invalid_argument",
                "Malformed host request: " + error.Message
            );
        }
        if (fields.GetValueOrDefault("method") is not string method)
            throw new NativeChannelException("invalid_argument", "Host request has no method.");
        var contract = handler.Contract;
        var hash = fields.GetValueOrDefault("hash") as string;
        if (hash != contract.Hash)
            throw new NativeChannelException(
                "contract_mismatch",
                $"{contract.Name}: native caller was generated from contract hash {hash ?? "(none)"}, C# contract is v{contract.Version} (hash {contract.Hash}). Run 'dotnative plugin generate' and rebuild the native plugin."
            );
        IReadOnlyDictionary<string, object?> arguments = fields.GetValueOrDefault(
            "arguments"
        ) switch
        {
            null => new Dictionary<string, object?>(0),
            Dictionary<string, object?> map => map,
            _ => throw new NativeChannelException(
                "invalid_argument",
                "Host request arguments are not a map."
            ),
        };
        var kind = handler.Describe(method);
        if (kind == NativeCallbackKind.Unknown)
            throw new NativeChannelException(
                "not_implemented",
                $"{contract.Name}: callback method '{method}' is not implemented."
            );
        return new(request, handler, method, arguments, kind);
    }

    private static (uint Status, object? Value) Fail(Exception error) =>
        error switch
        {
            OperationCanceledException => (2, null),
            PluginException plugin => (1, ErrorMap(plugin.Code, plugin.Message, plugin.Details)),
            _ => (
                1,
                ErrorMap(
                    "exception",
                    error.Message,
                    error.GetType().FullName ?? error.GetType().Name
                )
            ),
        };

    private static Dictionary<string, object?> ErrorMap(
        string code,
        string message,
        object? details
    )
    {
        var map = new Dictionary<string, object?> { ["code"] = code, ["message"] = message };
        if (details is not null)
            map["details"] = details;
        return map;
    }

    /// <summary>Encodes [status][value]; values the codec rejects become <c>invalid_reply</c>.</summary>
    private static byte[] EncodeOutcome(
        uint status,
        object? value,
        int prefix,
        out uint finalStatus
    )
    {
        byte[] body;
        finalStatus = status;
        try
        {
            body = PluginCodec.Encode(value);
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentException)
        {
            finalStatus = 1;
            var failure =
                status == 1 && value is Dictionary<string, object?> map
                    ? map.GetValueOrDefault("code") as string ?? "exception"
                    : null;
            body = PluginCodec.Encode(
                ErrorMap(
                    "invalid_reply",
                    "The callback reply cannot be encoded: "
                        + error.Message
                        + (failure is null ? "" : $" (while reporting '{failure}')"),
                    null
                )
            );
        }
        var result = new byte[prefix + 4 + body.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(prefix), finalStatus);
        body.CopyTo(result, prefix + 4);
        return result;
    }

    internal static byte[] HostErrorReply(long id, string code, string message)
    {
        var reply = EncodeOutcome(1, ErrorMap(code, message, null), 8, out _);
        BinaryPrimitives.WriteInt64LittleEndian(reply, id);
        return reply;
    }

    private (uint Status, object? Value) RunInline(HostCall call)
    {
        try
        {
            return (0, call.Handler.Invoke(call.Method, call.Arguments));
        }
        catch (Exception error)
        {
            return Fail(error);
        }
    }

    /// <summary>
    /// Release sync path: runs a synchronous callback inline on the calling thread and returns
    /// the reply bytes [call id][status][value]. Never throws.
    /// </summary>
    public byte[] InvokeHostInline(ReadOnlySpan<byte> request)
    {
        long id = request.Length >= 8 ? BinaryPrimitives.ReadInt64LittleEndian(request) : 0;
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
                return HostErrorReply(id, "disposed", "The host session has stopped.");
            var parsed = ParseHostRequest(request);
            if (parsed.Kind != 1)
                throw new NativeChannelException(
                    "invalid_argument",
                    "A synchronous host call must be an invoke request."
                );
            var call = Prepare(parsed);
            if (call.Kind is not (NativeCallbackKind.Sync or NativeCallbackKind.SyncBackground))
                throw new NativeChannelException(
                    "sync_unsupported",
                    $"{call.Handler.Contract.Name}: callback method '{call.Method}' is asynchronous and cannot be called synchronously."
                );
            var (status, value) = RunInline(call);
            var reply = EncodeOutcome(status, value, 8, out _);
            BinaryPrimitives.WriteInt64LittleEndian(reply, id);
            return reply;
        }
        catch (Exception error)
        {
            var (status, value) = Fail(error);
            var reply = EncodeOutcome(status, value, 8, out _);
            BinaryPrimitives.WriteInt64LittleEndian(reply, id);
            return reply;
        }
    }

    /// <summary>
    /// Preview sync host call from any thread. Executes on the UI thread (inline in a blocked
    /// sync wait, otherwise posted), except <c>SyncBackground</c> methods, which run on the caller.
    /// </summary>
    public void AcceptSyncHostCall(byte[] request, Action<byte[]> reply)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(reply);
        bool background = false;
        try
        {
            var parsed = ParseHostRequest(request);
            background =
                parsed.Kind == 1
                && _hostHandlers.TryGetValue(parsed.Channel, out var registration)
                && registration.Handler is { } handler
                && PeekKind(handler, parsed.Payload) == NativeCallbackKind.SyncBackground;
        }
        catch (Exception error) when (error is not OutOfMemoryException) { }
        if (background)
        {
            Deliver(request, reply);
            return;
        }
        _syncHostCalls.Enqueue((request, reply));
        // Publish first so either this reader or Dispose drains the call, even
        // when the UI pump has already stopped. Deliver rejects retired sessions.
        if (Volatile.Read(ref _disposed) != 0)
        {
            DrainSyncHostCalls();
            return;
        }
        SignalUiWaiter();
        try
        {
            dispatcher.Post(DrainSyncHostCalls);
        }
        catch (Exception)
        {
            // A stopped dispatcher: a waiting UI thread (or Dispose) still drains the queue.
        }
    }

    private void SignalUiWaiter()
    {
        try
        {
            Volatile.Read(ref _uiWaiter)?.Set();
        }
        catch (ObjectDisposedException) { } // The UI thread already left its wait.
    }

    private static NativeCallbackKind PeekKind(NativeCallbackHandler handler, byte[] payload) =>
        PluginCodec.Decode(payload) is Dictionary<string, object?> fields
        && fields.GetValueOrDefault("method") is string method
            ? handler.Describe(method)
            : NativeCallbackKind.Unknown;

    private void Deliver(byte[] request, Action<byte[]> reply)
    {
        byte[] result;
        try
        {
            result = InvokeHostInline(request);
        }
        catch (Exception error)
        {
            result = HostErrorReply(0, "exception", error.Message);
        }
        try
        {
            reply(result);
        }
        catch (Exception)
        { /* The peer is gone. */
        }
    }

    private void DrainSyncHostCalls()
    {
        while (_syncHostCalls.TryDequeue(out var item))
            Deliver(item.Request, item.Reply);
    }

    /// <summary>Async host request from native (UI thread): kind 1 invokes, kind 2 cancels.</summary>
    public void AcceptHostCall(ReadOnlySpan<byte> message)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;
        var request = ParseHostRequest(message);
        if (request.Kind == 2)
        {
            // A cancel must not overtake the invoke it belongs to: off the UI thread the invoke is
            // posted, so the cancel is posted behind it.
            if (dispatcher.CheckAccess())
                CancelHost(request.Id);
            else
                dispatcher.Post(() => CancelHost(request.Id));
            return;
        }
        if (request.Kind != 1)
        {
            ReplyHost(
                request,
                1,
                ErrorMap("invalid_argument", $"Unknown host request kind {request.Kind}.", null)
            );
            return;
        }
        if (!dispatcher.CheckAccess())
        {
            dispatcher.Post(() => ExecuteHost(request));
            return;
        }
        ExecuteHost(request);
    }

    private void CancelHost(long id)
    {
        if (!_hostCalls.TryGetValue(id, out var cancellation))
            return;
        try
        {
            cancellation.Cancel();
        }
        catch (ObjectDisposedException) { }
    }

    private void ExecuteHost(HostRequest request)
    {
        HostCall call;
        try
        {
            call = Prepare(request);
        }
        catch (Exception error)
        {
            var (status, value) = Fail(error);
            ReplyHost(request, status, value);
            return;
        }
        switch (call.Kind)
        {
            case NativeCallbackKind.SyncBackground:
                _ = Task.Run(() =>
                {
                    var (status, value) = RunInline(call);
                    ReplyHost(request, status, value);
                });
                break;
            case NativeCallbackKind.Sync:
            {
                var (status, value) = RunInline(call);
                ReplyHost(request, status, value);
                break;
            }
            case NativeCallbackKind.AsyncBackground:
            {
                // Registered before the hop so a cancel that follows the invoke finds the call.
                var cancellation = RegisterHostCall(call);
                _ = Task.Run(() => RunAsyncHost(call, cancellation));
                break;
            }
            default:
                _ = RunAsyncHost(call, RegisterHostCall(call));
                break;
        }
    }

    private CancellationTokenSource RegisterHostCall(HostCall call)
    {
        var cancellation = new CancellationTokenSource();
        _hostCalls[call.Request.Id] = cancellation;
        return cancellation;
    }

    private async Task RunAsyncHost(HostCall call, CancellationTokenSource cancellation)
    {
        using var owned = cancellation;
        var request = call.Request;
        uint status;
        object? value;
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
                cancellation.Cancel();
            value = await call
                .Handler.InvokeAsync(call.Method, call.Arguments, cancellation.Token)
                .ConfigureAwait(false);
            status = 0;
        }
        catch (Exception error)
        {
            (status, value) = Fail(error);
        }
        finally
        {
            _hostCalls.TryRemove(request.Id, out _);
        }
        ReplyHost(request, status, value);
    }

    private void ReplyHost(HostRequest request, uint status, object? value)
    {
        var sender = transport;
        if (sender is null || Volatile.Read(ref _disposed) != 0)
            return;
        var packet = EncodeOutcome(status, value, 16, out _);
        BinaryPrimitives.WriteInt64LittleEndian(packet, request.Id);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8), request.Channel);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(12), 4);
        // Native delivers kind 4 on the UI thread; never write from a pool thread.
        void Send()
        {
            try
            {
                sender.SendPlugin(packet);
            }
            catch (Exception)
            { /* The session is ending; nothing is waiting for this reply. */
            }
        }
        if (dispatcher.CheckAccess())
            Send();
        else
        {
            try
            {
                dispatcher.Post(Send);
            }
            catch (Exception) { }
        }
    }
}
