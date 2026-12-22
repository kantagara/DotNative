using System.Buffers.Binary;
using DotNative;
using DotNative.FilePicker;
using DotNative.Plugins;
using Microsoft.Extensions.DependencyInjection;

internal static class FilePickerTests
{
    private static readonly ChannelId PickerId = NamedChannels.GetId("dotnative.file-picker", 1);
    private static readonly ChannelId MetaId = NamedChannels.GetId(
        "dotnative.file-picker#contract",
        1
    );

    public static void Run()
    {
        // The original ownership scenario against a legacy native (no meta channel: describe
        // answers missing_plugin, as the core does for an unregistered channel) and against a
        // generated native that answers the handshake.
        using (var fixture = new Fixture(NativeKind.Typed))
        {
            Check(
                Pump(fixture.Picker.PickFilePathAsync(), fixture.Dispatcher) == "/tmp/Ž/App.csproj"
            );
            Check(Pump(fixture.Picker.PickFolderAsync(), fixture.Dispatcher) is null);
            Check(!fixture.Transport.HasMethod("openRead"));
        }
        DesktopDestinations();
        Many(false);
        Many(true);
        Ownership(NativeKind.Legacy);
        Ownership(NativeKind.Typed);
        CancelWhileHandshakePendingSendsNothing();
        CancelPickIsOrderedAfterFirstPick();
        WireCompatibility();
        ErrorsPassThroughAsNativeChannelExceptions();
        ReleaseToleratesDisconnect();
        ContractMismatchSurfaces();
        InvalidReadResultIsRejected();
    }

    private static void DesktopDestinations()
    {
        using var fixture = new Fixture(NativeKind.Typed);
        var picker = fixture.Picker;
        foreach (var invalid in new[] { "", "../private", "file/name", "a:b", "a\\b", ".." })
        {
            try
            {
                Pump(picker.PickSaveFilePathAsync(invalid), fixture.Dispatcher);
                throw new Exception("Accepted a path as a suggested file name");
            }
            catch (ArgumentException) { }
        }
        foreach (string[] invalid in new string[][] { [], [""], ["*.txt"], ["txt;*"], [".txt"] })
        {
            try
            {
                Pump(picker.PickFilteredFilePathAsync(invalid), fixture.Dispatcher);
                throw new Exception("Accepted an invalid filter");
            }
            catch (ArgumentException) { }
        }
        try
        {
            Pump(
                picker.PickSaveFilePathAsync(
                    "safe.txt",
                    cancellationToken: new CancellationToken(true)
                ),
                fixture.Dispatcher
            );
            throw new Exception("Expected cancellation");
        }
        catch (OperationCanceledException) { }
        Check(!fixture.Transport.HasMethod("chooseFile"));
        Check(
            Pump(picker.PickFilteredFilePathAsync(["Cs", "CS", "csproj"]), fixture.Dispatcher)
                == "/tmp/Ž/App.cs"
        );
        Check(
            Pump(picker.PickSaveFilePathAsync("Ž.txt", ["TXT"]), fixture.Dispatcher) == "/tmp/Ž.txt"
        );
        Check(Pump(picker.PickSaveFilePathAsync("cancel"), fixture.Dispatcher) is null);
        fixture.Transport.FailNext = ("file_access_failed", "Denied");
        try
        {
            Pump(picker.PickSaveFilePathAsync("denied.txt"), fixture.Dispatcher);
            throw new Exception("Expected access denial");
        }
        catch (PluginException error)
        {
            Check(error.Code == "file_access_failed");
        }
        Check(!fixture.Transport.HasMethod("openRead"));
    }

    private static void Many(bool cancel)
    {
        using var fixture = new Fixture(NativeKind.Typed);
        var transport = fixture.Transport;
        var dispatcher = fixture.Dispatcher;
        using var token = new CancellationTokenSource();
        var pending = fixture.Picker.PickManyAsync(token.Token);
        Pump(() => transport.PickReceived, dispatcher);
        Check(transport.HasMethod("pickMany"));
        if (cancel)
            token.Cancel();
        transport.CompleteMany();
        try
        {
            var files = Pump(pending, dispatcher);
            Check(!cancel && files.Count == 2 && files[0].Name == "one" && files[1].Name == "two");
            Pump(files[0].DisposeAsync().AsTask(), dispatcher);
            var stream = Pump(files[1].OpenReadAsync(), dispatcher);
            Pump(stream.DisposeAsync().AsTask(), dispatcher);
            Pump(files[1].DisposeAsync().AsTask(), dispatcher);
        }
        catch (OperationCanceledException) when (cancel) { }
        Pump(() => transport.Released == 2, dispatcher);
    }

    private static void Ownership(NativeKind kind)
    {
        using var fixture = new Fixture(kind);
        var (picker, dispatcher, transport) = (
            fixture.Picker,
            fixture.Dispatcher,
            fixture.Transport
        );
        using var cancellation = new CancellationTokenSource();
        var pending = picker.PickAsync(cancellation.Token);
        Pump(() => transport.PickReceived, dispatcher);
        // Native success was queued just before the cancellation message arrives.
        cancellation.Cancel();
        transport.CompletePick();
        try
        {
            Pump(pending, dispatcher);
            throw new Exception("Expected cancellation");
        }
        catch (OperationCanceledException) { }
        // A file that arrives after the C# side cancelled is released, not leaked.
        Pump(() => transport.Released == 1, dispatcher);
        Check(transport.Released == 1);
        Check(transport.HasMethod("cancelPick"));

        var selection = picker.PickAsync();
        Pump(() => transport.PickReceived, dispatcher);
        transport.CompletePick();
        var file = Pump(selection, dispatcher)!;
        Check(file.Name == "sample.txt" && file.Length == 3);
        var stream = Pump(file.OpenReadAsync(), dispatcher);
        var buffer = new byte[8];
        int count = Pump(stream.ReadAsync(buffer).AsTask(), dispatcher);
        Check(count == 3 && buffer.AsSpan(0, count).SequenceEqual(new byte[] { 1, 2, 3 }));
        Pump(stream.DisposeAsync().AsTask(), dispatcher);
        Pump(file.DisposeAsync().AsTask(), dispatcher);
        Check(transport.Closed == 1 && transport.Released == 2);
        // The handshake runs once per session, and only against a native with a meta channel.
        Check(transport.Count("describe") == 1);
    }

    private static void CancelWhileHandshakePendingSendsNothing()
    {
        using var fixture = new Fixture(NativeKind.Typed);
        fixture.Transport.HoldMeta = true;
        using var cancellation = new CancellationTokenSource();
        var pending = fixture.Picker.PickAsync(cancellation.Token);
        Pump(() => fixture.Transport.HasMethod("describe"), fixture.Dispatcher);
        cancellation.Cancel();
        try
        {
            Pump(pending, fixture.Dispatcher);
            throw new Exception("Expected cancellation");
        }
        catch (OperationCanceledException) { }
        fixture.Transport.AnswerHeldMeta();
        for (var i = 0; i < 20; i++)
        {
            fixture.Dispatcher.Drain();
            Thread.Sleep(1);
        }
        // Cancelled before the request was sent: neither pick nor cancelPick reaches the native
        // side, so no dialog can be left open.
        Check(!fixture.Transport.HasMethod("pick"));
        Check(!fixture.Transport.HasMethod("cancelPick"));
    }

    private static void CancelPickIsOrderedAfterFirstPick()
    {
        // Repeated first picks (fresh session each time) cancelled right after the handshake:
        // cancelPick must never overtake its pick.
        for (var round = 0; round < 50; round++)
        {
            using var fixture = new Fixture(NativeKind.Typed);
            using var cancellation = new CancellationTokenSource();
            var pending = fixture.Picker.PickAsync(cancellation.Token);
            Pump(() => fixture.Transport.PickReceived, fixture.Dispatcher);
            cancellation.Cancel();
            fixture.Transport.CompletePick();
            try
            {
                Pump(pending, fixture.Dispatcher);
            }
            catch (OperationCanceledException) { }
            var order = fixture
                .Transport.Methods()
                .Where(m => m is "pick" or "cancelPick")
                .ToList();
            Check(order.SequenceEqual(new[] { "pick", "cancelPick" }));
        }
    }

    private static void WireCompatibility()
    {
        using var fixture = new Fixture(NativeKind.Legacy);
        var (picker, dispatcher, transport) = (
            fixture.Picker,
            fixture.Dispatcher,
            fixture.Transport
        );
        var selection = picker.PickAsync();
        Pump(() => transport.PickReceived, dispatcher);
        transport.CompletePick();
        var file = Pump(selection, dispatcher)!;
        var stream = Pump(file.OpenReadAsync(), dispatcher);
        Pump(stream.ReadAsync(new byte[100_000]).AsTask(), dispatcher);
        Pump(stream.DisposeAsync().AsTask(), dispatcher);
        Pump(file.DisposeAsync().AsTask(), dispatcher);

        // What the untyped client sent (MethodChannel.InvokeAsync with long arguments), compared
        // structurally so that map key order does not matter. Same size, same channel, kind 1.
        void Expect(string method, Dictionary<string, object?> arguments)
        {
            var packet = transport.Packet(method);
            Check(packet.Channel == PickerId.Value && packet.Kind == 1);
            var expected = PluginCodec.Encode(
                new Dictionary<string, object?> { ["method"] = method, ["arguments"] = arguments }
            );
            Check(packet.Payload.Length == expected.Length);
            Check(Same(PluginCodec.Decode(packet.Payload), PluginCodec.Decode(expected)));
        }
        var call =
            (Dictionary<string, object?>)PluginCodec.Decode(transport.Packet("pick").Payload)!;
        var operation = (long)((Dictionary<string, object?>)call["arguments"]!)["operation"]!;
        Expect("pick", new() { ["operation"] = operation });
        Expect("openRead", new() { ["handle"] = 1L });
        Expect("read", new() { ["handle"] = 2L, ["count"] = 65536L });
        Expect("closeStream", new() { ["handle"] = 2L });
        Expect("releaseFile", new() { ["handle"] = 1L });
        // A legacy native never sees a channel other than the original one, except the
        // handshake it answers as missing.
        Check(
            transport
                .AllPackets()
                .All(p => p.Channel == PickerId.Value || p.Channel == MetaId.Value)
        );
    }

    private static bool Same(object? left, object? right) =>
        (left, right) switch
        {
            (null, null) => true,
            (Dictionary<string, object?> a, Dictionary<string, object?> b) => a.Count == b.Count
                && a.All(pair => b.TryGetValue(pair.Key, out var other) && Same(pair.Value, other)),
            (byte[] a, byte[] b) => a.AsSpan().SequenceEqual(b),
            _ => left is not null && left.GetType() == right?.GetType() && left.Equals(right),
        };

    private static void ErrorsPassThroughAsNativeChannelExceptions()
    {
        using var fixture = new Fixture(NativeKind.Typed);
        var (picker, dispatcher, transport) = (
            fixture.Picker,
            fixture.Dispatcher,
            fixture.Transport
        );
        var selection = picker.PickAsync();
        Pump(() => transport.PickReceived, dispatcher);
        transport.CompletePick();
        var file = Pump(selection, dispatcher)!;
        transport.FailNext = ("file_access_failed", "Cannot open file");
        try
        {
            Pump(file.OpenReadAsync(), dispatcher);
            throw new Exception("Expected failure");
        }
        catch (NativeChannelException error)
        {
            // A PluginException subclass: existing catch filters keep working.
            Check(error is PluginException);
            Check(error.Code == "file_access_failed" && error.Message == "Cannot open file");
        }
        // A native that refuses the pick reports its code unchanged.
        transport.FailPick = ("busy", "A picker is already open.");
        try
        {
            Pump(picker.PickAsync(), dispatcher);
            throw new Exception("Expected failure");
        }
        catch (PluginException error)
        {
            Check(error.Code == "busy" && error is NativeChannelException);
        }
    }

    private static void ReleaseToleratesDisconnect()
    {
        using var fixture = new Fixture(NativeKind.Typed);
        var (picker, dispatcher, transport) = (
            fixture.Picker,
            fixture.Dispatcher,
            fixture.Transport
        );
        var selection = picker.PickAsync();
        Pump(() => transport.PickReceived, dispatcher);
        transport.CompletePick();
        var file = Pump(selection, dispatcher)!;
        transport.FailNext = ("disconnected", "The native side went away.");
        Pump(file.DisposeAsync().AsTask(), dispatcher); // must not throw
        // After the session is gone, disposal is a quiet no-op too.
        var second = picker.PickAsync();
        Pump(() => transport.PickReceived, dispatcher);
        transport.CompletePick();
        var other = Pump(second, dispatcher)!;
        fixture.Channels.Dispose();
        other.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private static void ContractMismatchSurfaces()
    {
        using var fixture = new Fixture(NativeKind.Typed);
        fixture.Transport.MetaHash = "ffffffffffffffff";
        try
        {
            Pump(fixture.Picker.PickAsync(), fixture.Dispatcher);
            throw new Exception("Expected mismatch");
        }
        catch (NativeContractMismatchException error)
        {
            Check(error.ActualHash == "ffffffffffffffff");
        }
        Check(!fixture.Transport.HasMethod("pick"));
    }

    private static void InvalidReadResultIsRejected()
    {
        using var fixture = new Fixture(NativeKind.Legacy);
        var (picker, dispatcher, transport) = (
            fixture.Picker,
            fixture.Dispatcher,
            fixture.Transport
        );
        var selection = picker.PickAsync();
        Pump(() => transport.PickReceived, dispatcher);
        transport.CompletePick();
        var file = Pump(selection, dispatcher)!;
        var stream = Pump(file.OpenReadAsync(), dispatcher);
        try
        {
            // The native returns 3 bytes for a 2 byte buffer.
            Pump(stream.ReadAsync(new byte[2]).AsTask(), dispatcher);
            throw new Exception("Expected failure");
        }
        catch (InvalidDataException) { }
    }

    private static T Pump<T>(Task<T> task, Dispatcher dispatcher)
    {
        Pump((Task)task, dispatcher);
        return task.GetAwaiter().GetResult();
    }

    private static void Pump(Task task, Dispatcher dispatcher)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!task.IsCompleted && DateTime.UtcNow < deadline)
        {
            dispatcher.Drain();
            Thread.Sleep(1);
        }
        task.WaitAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
    }

    private static void Pump(Func<bool> condition, Dispatcher dispatcher)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            dispatcher.Drain();
            Thread.Sleep(1);
        }
        Check(condition());
    }

    private static void Check(bool condition)
    {
        if (!condition)
            throw new Exception("File picker ownership contract failed");
    }

    private enum NativeKind
    {
        /// <summary>Hand-written native without a meta channel.</summary>
        Legacy,

        /// <summary>Generated native: answers describe with the contract hash.</summary>
        Typed,
    }

    private sealed class Fixture : IDisposable
    {
        private readonly ServiceProvider _services;

        public Fixture(NativeKind kind)
        {
            Dispatcher = new Dispatcher();
            Transport = new PickerTransport(kind);
            Channels = new PlatformChannels(Dispatcher, Transport);
            Transport.Channels = Channels;
            _services = new ServiceCollection()
                .AddSingleton<IPlatformChannels>(Channels)
                .AddFilePicker()
                .BuildServiceProvider();
            Picker = _services.GetRequiredService<IFilePicker>();
        }

        public Dispatcher Dispatcher { get; }
        public PickerTransport Transport { get; }
        public PlatformChannels Channels { get; }
        public IFilePicker Picker { get; }

        public void Dispose()
        {
            _services.Dispose();
            Channels.Dispose();
        }
    }

    private sealed record Packet(uint Channel, uint Kind, string Method, byte[] Payload);

    private sealed class PickerTransport(NativeKind kind) : IPluginTransport
    {
        public PlatformChannels Channels = null!;
        private byte[]? _pick;
        private byte[]? _heldMeta;
        private readonly object _gate = new();
        private readonly List<Packet> _packets = [];
        public int Released,
            Closed;
        public bool HoldMeta;
        public string? MetaHash;
        public (string Code, string Message)? FailNext;
        public (string Code, string Message)? FailPick;
        public bool PickReceived => Volatile.Read(ref _pick) is not null;

        public bool HasMethod(string method) => Count(method) > 0;

        public int Count(string method)
        {
            lock (_gate)
                return _packets.Count(p => p.Method == method);
        }

        public List<string> Methods()
        {
            lock (_gate)
                return _packets.Select(p => p.Method).ToList();
        }

        public List<Packet> AllPackets()
        {
            lock (_gate)
                return _packets.ToList();
        }

        public Packet Packet(string method)
        {
            lock (_gate)
                return _packets.First(p => p.Method == method);
        }

        public void SendPlugin(ReadOnlySpan<byte> message)
        {
            var packet = message.ToArray();
            var call = (Dictionary<string, object?>)PluginCodec.Decode(message[16..])!;
            var method = (string)call["method"]!;
            var channel = BinaryPrimitives.ReadUInt32LittleEndian(message[8..]);
            lock (_gate)
                _packets.Add(
                    new(
                        channel,
                        BinaryPrimitives.ReadUInt32LittleEndian(message[12..]),
                        method,
                        message[16..].ToArray()
                    )
                );
            if (channel == MetaId.Value)
            {
                if (kind == NativeKind.Legacy)
                    Fail(
                        packet,
                        "missing_plugin",
                        "No native plugin is registered for this channel."
                    );
                else if (HoldMeta)
                    _heldMeta = packet;
                else
                    AnswerMeta(packet);
                return;
            }
            if (FailNext is { } failure && method != "pick" && method != "cancelPick")
            {
                FailNext = null;
                Fail(packet, failure.Code, failure.Message);
                return;
            }
            switch (method)
            {
                case "chooseFile":
                    Check(channel == NamedChannels.GetId("dotnative.file-picker.paths", 1).Value);
                    var options = (Dictionary<string, object?>)call["arguments"]!;
                    var extensions = (object?[])options["extensions"]!;
                    var suggested = (string)options["name"]!;
                    if (suggested == "")
                    {
                        Check(extensions is ["cs", "csproj"]);
                        Reply(packet, "/tmp/Ž/App.cs");
                    }
                    else if (suggested == "cancel")
                    {
                        Check(extensions.Length == 0);
                        Reply(packet, null);
                    }
                    else
                    {
                        Check(suggested == "Ž.txt" && extensions is ["txt"]);
                        Reply(packet, "/tmp/Ž.txt");
                    }
                    break;
                case "choose":
                    Check(channel == NamedChannels.GetId("dotnative.file-picker.paths", 1).Value);
                    Reply(packet, (bool)call["arguments"]! ? null : "/tmp/Ž/App.csproj");
                    break;
                case "pickMany":
                case "pick":
                    if (FailPick is { } pickFailure)
                    {
                        FailPick = null;
                        Fail(packet, pickFailure.Code, pickFailure.Message);
                        break;
                    }
                    Volatile.Write(ref _pick, packet);
                    break;
                case "cancelPick":
                    Reply(packet, null);
                    break;
                case "openRead":
                    Reply(packet, 2L);
                    break;
                case "read":
                    Reply(packet, new byte[] { 1, 2, 3 });
                    break;
                case "closeStream":
                    Closed++;
                    Reply(packet, null);
                    break;
                case "releaseFile":
                    Released++;
                    Reply(packet, null);
                    break;
                default:
                    throw new Exception("Unexpected method");
            }
        }

        public void AnswerHeldMeta()
        {
            if (_heldMeta is { } packet)
                AnswerMeta(packet);
        }

        private void AnswerMeta(byte[] packet) =>
            Reply(
                packet,
                new Dictionary<string, object?>
                {
                    ["version"] = 1L,
                    ["hash"] = MetaHash ?? FilePickerApiRegistration.Contract.Hash,
                    ["generator"] = 1L,
                }
            );

        public void CompleteMany()
        {
            var packet = _pick!;
            _pick = null;
            Reply(
                packet,
                new object[]
                {
                    new Dictionary<string, object?>
                    {
                        ["handle"] = 1L,
                        ["name"] = "one",
                        ["length"] = 2L,
                    },
                    new Dictionary<string, object?>
                    {
                        ["handle"] = 2L,
                        ["name"] = "two",
                        ["length"] = null,
                    },
                }
            );
        }

        public void CompletePick()
        {
            var packet = _pick!;
            _pick = null;
            Reply(
                packet,
                new Dictionary<string, object?>
                {
                    ["handle"] = 1L,
                    ["name"] = "sample.txt",
                    ["length"] = 3L,
                }
            );
        }

        private void Fail(byte[] request, string code, string message) =>
            Send(
                request,
                1,
                new Dictionary<string, object?> { ["code"] = code, ["message"] = message }
            );

        private void Reply(byte[] request, object? value) => Send(request, 0, value);

        private void Send(byte[] request, uint status, object? value)
        {
            var payload = PluginCodec.Encode(value);
            var reply = new byte[12 + payload.Length];
            request.AsSpan(0, 8).CopyTo(reply);
            BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(8), status);
            payload.CopyTo(reply, 12);
            Channels.AcceptReply(reply);
        }
    }
}
