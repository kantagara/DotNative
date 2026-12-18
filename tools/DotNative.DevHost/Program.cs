using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Reflection.Metadata;
using DotNative.Hosting;

namespace DotNative.Development;

internal static class Program
{
    private const int Limit = 16 * 1024 * 1024;

    internal const string Usage =
        "Usage: DotNative.DevHost <IOS|Android|MacOS|Windows|Linux> [--once]\n"
        + "Environment: DOTNATIVE_PREVIEW_TOKEN (per-launch hex secret), DOTNATIVE_PREVIEW_PORT "
        + "(0 = ephemeral; requires DOTNATIVE_PREVIEW_PORT_FILE), DotNativePreviewReadyFile.";

    /// <summary>Parses the command line; returns null (with an error) on invalid input.</summary>
    internal static (NativePlatform Platform, bool Once)? ParseArguments(
        string[] args,
        out string? error
    )
    {
        error = null;
        bool once = false;
        var positional = new List<string>();
        foreach (var arg in args)
        {
            if (arg == "--once")
                once = true;
            else if (arg.StartsWith('-'))
            {
                error = $"Unknown option '{arg}'.";
                return null;
            }
            else
                positional.Add(arg);
        }
        if (positional.Count != 1)
        {
            error = "Expected exactly one platform argument.";
            return null;
        }
        // Names only: Enum.TryParse would also accept numbers such as "7".
        var name = Enum.GetNames<NativePlatform>()
            .FirstOrDefault(n =>
                n != nameof(NativePlatform.Unknown)
                && string.Equals(n, positional[0], StringComparison.OrdinalIgnoreCase)
            );
        if (name is null)
        {
            error = $"Unknown platform '{positional[0]}'.";
            return null;
        }
        return (Enum.Parse<NativePlatform>(name), once);
    }

    public static void Main(string[] args)
    {
        if (ParseArguments(args, out var argumentError) is not (var platform, var singleSession))
        {
            Console.Error.WriteLine($"DotNative.DevHost: {argumentError}\n{Usage}");
            Environment.ExitCode = 2;
            return;
        }
        byte[]? key;
        try
        {
            key = PreviewAuthentication.TakeToken();
        }
        catch (ArgumentException error)
        {
            Console.Error.WriteLine($"DotNative.DevHost: {error.Message}");
            Environment.ExitCode = 2;
            return;
        }
        if (key is null)
            Console.Error.WriteLine(
                $"Warning: {PreviewAuthentication.TokenVariable} is not set; accepting unauthenticated loopback renderers. Launch through `dotnative run` to authenticate the preview."
            );
        var port = 4970 + (int)platform;
        string? portFile = null;
        if (Environment.GetEnvironmentVariable("DOTNATIVE_PREVIEW_PORT") is { } configuredPort)
        {
            if (!ushort.TryParse(configuredPort, out var parsedPort))
            {
                Console.Error.WriteLine(
                    "DotNative.DevHost: DOTNATIVE_PREVIEW_PORT must be between 0 and 65535."
                );
                Environment.ExitCode = 2;
                return;
            }
            port = parsedPort;
            if (port == 0)
            {
                portFile = Environment.GetEnvironmentVariable("DOTNATIVE_PREVIEW_PORT_FILE");
                if (string.IsNullOrEmpty(portFile))
                {
                    Console.Error.WriteLine(
                        "DotNative.DevHost: DOTNATIVE_PREVIEW_PORT=0 requires DOTNATIVE_PREVIEW_PORT_FILE to publish the bound port."
                    );
                    Environment.ExitCode = 2;
                    return;
                }
            }
        }
        var listener = new TcpListener(IPAddress.Loopback, port);
        try
        {
            listener.Start(3);
        }
        catch (SocketException error)
            when (error.SocketErrorCode == SocketError.AddressAlreadyInUse)
        {
            Console.Error.WriteLine(
                $"DotNative preview port {port} is already in use. Stop the existing preview session or select another DOTNATIVE_PREVIEW_PORT."
            );
            Environment.ExitCode = 1;
            return;
        }
        if (portFile is not null)
        {
            // Publish atomically so a polling launcher never reads a partial port.
            var bound = ((IPEndPoint)listener.LocalEndpoint).Port;
            var temporary = portFile + ".tmp";
            File.WriteAllText(
                temporary,
                bound.ToString(System.Globalization.CultureInfo.InvariantCulture)
            );
            File.Move(temporary, portFile, overwrite: true);
        }
        if (
            Environment.GetEnvironmentVariable("DotNativePreviewReadyFile") is { Length: > 0 } ready
        )
            File.WriteAllText(ready, Environment.ProcessId.ToString());
        Console.WriteLine(
            $"DotNative UI preview: {platform}, {listener.LocalEndpoint}, PID {Environment.ProcessId}"
        );
        Console.WriteLine(
            $"Code updates enabled: {MetadataUpdater.IsSupported}. Channel plugins execute on the native device. Direct native imports are release-only."
        );
        try
        {
            while (true)
            {
                using var client = listener.AcceptTcpClient();
                client.NoDelay = true;
                bool sessionStarted = false;
                try
                {
                    Run(client, platform, key, out sessionStarted);
                }
                catch (Exception error)
                {
                    Console.Error.WriteLine(
                        sessionStarted
                            ? $"Preview ended: {error}"
                            : $"Preview connection rejected before handshake: {error.Message}"
                    );
                }
                if (singleSession && sessionStarted)
                    break;
            }
        }
        finally
        {
            listener.Stop();
        }
    }

    private static void Run(
        TcpClient client,
        NativePlatform platform,
        byte[]? key,
        out bool sessionStarted
    )
    {
        sessionStarted = false;
        using var stream = client.GetStream();
        // A cancelled connect or port probe must not consume --once, and a
        // client that never sends a hello must not block subsequent launches.
        stream.ReadTimeout = 5000;
        // Authenticate before any UI or plugin channel exists for this peer.
        var (kind, hello) = PreviewAuthentication.Accept(stream, key);
        if (
            kind != 1
            || hello.Length is not (20 or 32)
            || U32(hello, 0) != 1
            || U32(hello, 4) != (uint)platform
        )
            throw new InvalidDataException("Incompatible native preview handshake.");
        stream.ReadTimeout = Timeout.Infinite;
        sessionStarted = true;
        using var dispatcher = new PreviewDispatcher();
        var uiContext = new DispatcherSynchronizationContext(dispatcher);
        using var context = new CancellationTokenSource();
        var transport = new PreviewTransport(stream, platform);
        var session = ApplicationSession.Begin(
            PreviewEntry.Invoke,
            dispatcher,
            transport,
            Float(hello, 8),
            Float(hello, 12),
            (ThemeMode)U32(hello, 16),
            hello.Length == 32
                ? ReadAccessibility(hello.AsSpan(20).ToArray())
                : AccessibilityPreferences.Default
        );
        Exception? failure = null;
        bool connected = true;
        var inspector = key is null
            ? null
            : PreviewInspection.Start(dispatcher, session, transport, platform, context.Token);
        var reader = Task.Run(() =>
        {
            try
            {
                while (!context.IsCancellationRequested)
                {
                    var packet = Read(stream);
                    if (packet.Kind == 14 && inspector != null)
                    {
                        inspector.Receive(packet.Body);
                        continue;
                    }
                    if (packet.Kind == 7)
                    {
                        // Plugin replies complete pending calls (including a UI thread
                        // blocked in a sync call), so they must not wait for the UI queue.
                        // AcceptReply is thread-safe; ordering relative to other messages only
                        // matters through task continuations, which resume via the dispatcher.
                        try
                        {
                            session.Channels.AcceptReply(packet.Body);
                        }
                        catch (Exception error) when (error is InvalidDataException)
                        {
                            dispatcher.Post(() => throw error);
                        }
                        continue;
                    }
                    if (packet.Kind == 11)
                    {
                        // Off the reader thread so a SyncBackground handler can wait for replies.
                        ThreadPool.UnsafeQueueUserWorkItem(
                            _ =>
                                session.Channels.AcceptSyncHostCall(
                                    packet.Body,
                                    reply => transport.SendSyncHostReply(reply)
                                ),
                            null
                        );
                        continue;
                    }
                    dispatcher.Post(() => Handle(session, transport, packet.Kind, packet.Body));
                }
            }
            catch (Exception error)
                when (error is IOException or SocketException or ObjectDisposedException)
            {
                dispatcher.Post(() =>
                {
                    failure = error;
                    connected = false;
                });
            }
        });
        Console.WriteLine(
            "Native preview connected. Application entry point is running. "
                + (
                    MetadataUpdater.IsSupported
                        ? "Supported code edits preserve this session."
                        : "Source edits rebuild this session."
                )
        );
        try
        {
            while (connected)
            {
                uiContext.Run(dispatcher.Pump);
                if (session.Startup.IsFaulted)
                    session.Startup.GetAwaiter().GetResult();
            }
        }
        finally
        {
            context.Cancel();
            transport.Disconnect();
            client.Close();
            // A reader blocked on a full queue must not deadlock shutdown.
            dispatcher.ReleaseProducers();
            // Keep pumping the UI context while scoped services perform async cleanup.
            var stopping = session.DisposeAsync().AsTask();
            while (!stopping.IsCompleted)
                uiContext.Run(dispatcher.Pump);
            stopping.GetAwaiter().GetResult();
            reader.GetAwaiter().GetResult();
        }
        if (failure is not null)
            Console.WriteLine("Native preview disconnected; application session disposed.");
    }

    private static void Handle(
        ApplicationSession session,
        PreviewTransport transport,
        uint kind,
        byte[] body
    )
    {
        switch (kind)
        {
            case 16 when body.Length == 4 && transport.Target.Platform == NativePlatform.MacOS:
                transport.InvokeMenu(U32(body, 0));
                break;
            case 9 when body.Length == 0:
                session.MountedHost?.AdvanceAnimationFrame();
                transport.AcknowledgeFrame();
                break;
            case 8 when body.Length == 12:
                session.SetSystemAccessibility(ReadAccessibility(body));
                break;
            case 10:
                session.Channels.AcceptHostCall(body);
                break;
            case 6 when body.Length == 0:
                transport.ConfirmFrame();
                break;
            case 2 when body.Length == 8:
                session.Resize(Float(body, 0), Float(body, 4));
                break;
            case 3 when body.Length >= 16:
                if (session.MountedHost is { } host)
                    NativeTransport.DispatchEvent(body, host);
                break;
            case 4 when body.Length == 4:
                session.SetSystemTheme((ThemeMode)U32(body, 0));
                break;
            case 5 when body.Length == 4:
                session.SetActivity((ApplicationActivity)U32(body, 0));
                break;
            default:
                throw new InvalidDataException($"Invalid preview message {kind}.");
        }
    }

    private static AccessibilityPreferences ReadAccessibility(byte[] body)
    {
        uint motion = U32(body, 0),
            contrast = U32(body, 8);
        if (motion > 1 || contrast > 1)
            throw new InvalidDataException("Invalid accessibility flags.");
        return new(motion != 0, Float(body, 4), contrast != 0);
    }

    private static uint U32(byte[] bytes, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset));

    private static float Float(byte[] bytes, int offset)
    {
        float value = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(offset));
        return float.IsFinite(value)
            ? value
            : throw new InvalidDataException("Non-finite native value.");
    }

    private static (uint Kind, byte[] Body) Read(NetworkStream stream)
    {
        Span<byte> header = stackalloc byte[8];
        stream.ReadExactly(header);
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        if (length > Limit)
            throw new InvalidDataException("Preview message exceeds the size limit.");
        byte[] bytes = new byte[(int)length];
        stream.ReadExactly(bytes);
        return (BinaryPrimitives.ReadUInt32LittleEndian(header), bytes);
    }
}

internal sealed class PreviewTransport(NetworkStream stream, NativePlatform platform)
    : ICommandTransport,
        IPreviewMenu,
        DotNative.Plugins.IPluginTransport
{
    public event Action<uint>? Invoked;

    internal void InvokeMenu(uint command) => Invoked?.Invoke(command);

    private volatile bool _connected = true;
    private readonly Queue<long> frames = new();
    private long displayedRevision = -1;

    public void ConfirmFrame()
    {
        if (!frames.TryDequeue(out var revision))
            throw new InvalidDataException("Native renderer acknowledged an unsent frame.");
        if (revision <= displayedRevision)
            return;
        displayedRevision = revision;
        Console.WriteLine(
            $"[preview] Displayed build {PreviewRevision.BuildId}, managed update {revision} (native frame committed)."
        );
    }

    public void Disconnect() => _connected = false;

    public PresentationTarget Target { get; } = new(platform);

    public void Flush(ReadOnlySpan<byte> commands)
    {
        if (!_connected)
            return;
        frames.Enqueue(PreviewRevision.Current);
        Send(100, commands);
    }

    public void RequestGeometry(long nonce)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, nonce);
        Send(104, bytes);
    }

    public void AcknowledgeFrame() => Send(102, []);

    public void SendPlugin(ReadOnlySpan<byte> message)
    {
        if (!_connected)
            throw new DotNative.Plugins.PluginException(
                "disconnected",
                "The native preview disconnected."
            );
        Send(101, message);
    }

    /// <summary>Answers a device-side sync host call (envelope 103); any thread.</summary>
    public void SendSyncHostReply(byte[] reply) => Send(103, reply);

    private readonly object _writeLock = new();

    // The UI thread and sync-host-call replies (SyncBackground methods) can both write.
    private void Send(uint kind, ReadOnlySpan<byte> commands)
    {
        if (!_connected)
            return;
        Span<byte> header = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(header, kind);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], checked((uint)commands.Length));
        lock (_writeLock)
        {
            stream.Write(header);
            stream.Write(commands);
        }
    }
}

/// <summary>
/// UI-thread queue for the preview host. Cross-thread producers (the socket
/// reader, thread-pool continuations) get backpressure: when the bounded queue
/// is full they wait for the UI thread to drain it, which in turn stops reading
/// the socket and lets TCP flow control slow the renderer. Posts from the UI
/// thread itself never block (that would deadlock) and go to a local overflow.
/// </summary>
internal sealed class PreviewDispatcher : IUiDispatcher, IDisposable
{
    internal const int Capacity = 1024;
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private readonly BlockingCollection<Action> _queue = new(Capacity);
    private readonly ConcurrentQueue<Action> _overflow = new();
    private readonly CancellationTokenSource _closing = new();

    public bool CheckAccess() => Environment.CurrentManagedThreadId == _thread;

    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (CheckAccess() || _closing.IsCancellationRequested)
        {
            _overflow.Enqueue(action);
            return;
        }
        try
        {
            _queue.Add(action, _closing.Token);
        }
        catch (OperationCanceledException)
        {
            // Shutdown began while waiting: keep the work so cleanup can run it.
            _overflow.Enqueue(action);
        }
    }

    /// <summary>Unblocks producers waiting for room; later posts are queued without a bound.</summary>
    public void ReleaseProducers() => _closing.Cancel();

    public void Pump()
    {
        if (!CheckAccess())
            throw new InvalidOperationException("Wrong preview dispatcher thread.");
        // Alternate sources so neither a self-reposting UI continuation nor a
        // busy socket can starve the other.
        _preferOverflow = !_preferOverflow;
        Action? pending;
        bool found = _preferOverflow
            ? _overflow.TryDequeue(out pending) || _queue.TryTake(out pending)
            : _queue.TryTake(out pending) || _overflow.TryDequeue(out pending);
        if (found || _queue.TryTake(out pending, 16))
            pending!();
    }

    private bool _preferOverflow;

    public void Dispose()
    {
        _closing.Cancel();
        _queue.Dispose();
        _closing.Dispose();
    }
}
