using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace DotNative;

public interface ICommandTransport
{
    PresentationTarget Target => PresentationTarget.Local;

    // Synchronous borrowed span. Implementations must consume it before returning.
    void Flush(ReadOnlySpan<byte> commands);
}

/// <summary>
/// The managed DotNative package and the loaded native core speak incompatible
/// wire/ABI protocol versions. Both must come from the same DotNative release.
/// </summary>
public sealed class NativeProtocolMismatchException : Exception
{
    public NativeProtocolMismatchException(
        uint managedVersion,
        uint nativeVersion,
        uint nativeMinimumVersion,
        string message
    )
        : base(message)
    {
        ManagedVersion = managedVersion;
        NativeVersion = nativeVersion;
        NativeMinimumVersion = nativeMinimumVersion;
    }

    /// <summary>Protocol version written by this managed DotNative package.</summary>
    public uint ManagedVersion { get; }

    /// <summary>Newest protocol version the native core speaks.</summary>
    public uint NativeVersion { get; }

    /// <summary>Oldest protocol version the native core still accepts.</summary>
    public uint NativeMinimumVersion { get; }
}

public sealed class NativeTransport : ICommandTransport, Plugins.IPluginTransport
{
    private static volatile bool s_protocolVerified;

    /// <summary>
    /// Verifies once per process that the loaded native core accepts
    /// <see cref="CommandBuffer.ProtocolVersion"/>. Called automatically before the
    /// first native flush, plugin request or event poll; hosts may call it earlier
    /// to fail fast at startup.
    /// </summary>
    /// <exception cref="NativeProtocolMismatchException">The packages are misaligned.</exception>
    public static void EnsureCompatibleNativeCore()
    {
        if (s_protocolVerified)
            return;
        uint native,
            minimum;
        try
        {
            native = NativeMethods.ProtocolVersion();
            minimum = NativeMethods.MinProtocolVersion();
        }
        catch (EntryPointNotFoundException)
        {
            // Cores before protocol v2 did not export the version functions.
            native = minimum = 1;
        }
        ValidateNativeProtocol(CommandBuffer.ProtocolVersion, native, minimum);
        s_protocolVerified = true;
    }

    /// <summary>Compatibility rule: the native core accepts [minimum, native].</summary>
    internal static void ValidateNativeProtocol(uint managed, uint native, uint minimum)
    {
        if (minimum <= managed && managed <= native)
            return;
        string fix =
            managed > native
                ? "The native core is older: update the native core library (libcore / the DotNative native runtime package or runner) to the same DotNative release as the managed DotNative package."
                : "The native core is newer: update the managed DotNative package to the same DotNative release as the native core library.";
        throw new NativeProtocolMismatchException(
            managed,
            native,
            minimum,
            $"DotNative protocol mismatch: the managed DotNative package writes protocol v{managed}, but the loaded native core speaks v{native} (accepts v{minimum}..v{native}). {fix}"
        );
    }

    public void ResetPlugins() => NativeMethods.ResetPlugins();

    public unsafe void SendPlugin(ReadOnlySpan<byte> message)
    {
        EnsureCompatibleNativeCore();
        fixed (byte* bytes = message)
            if (NativeMethods.SendPlugin(bytes, (nuint)message.Length) != 0)
                throw new Plugins.PluginException(
                    "transport",
                    "Native plugin request was rejected."
                );
    }

    /// <summary>Dispatches queued plugin replies, then queued native-to-C# host requests.</summary>
    public void DispatchPluginReplies(Plugins.PlatformChannels channels)
    {
        PumpReplies(channels);
        DispatchHostCalls(channels);
    }

    /// <summary>In-process: replies for synchronous native handlers are already queued.</summary>
    public bool TryPumpReplies(Plugins.PlatformChannels channels)
    {
        PumpReplies(channels);
        return true;
    }

    private unsafe void PumpReplies(Plugins.PlatformChannels channels)
    {
        for (int i = 0; i < 256; i++)
        {
            nuint size;
            fixed (byte* bytes = _events)
                size = NativeMethods.PollPlugin(bytes, (nuint)_events.Length);
            if (size == 0)
                return;
            if (size > Plugins.PluginCodec.MaximumBytes + 12)
                throw new InvalidDataException("Invalid plugin reply size.");
            if (size > (nuint)_events.Length)
            {
                Array.Resize(ref _events, (int)size);
                i--;
                continue;
            }
            channels.AcceptReply(_events.AsSpan(0, (int)size));
        }
    }

    private unsafe void DispatchHostCalls(Plugins.PlatformChannels channels)
    {
        // Host handlers can re-enter (sync calls pump replies), so they get their own buffer.
        for (int i = 0; i < 256; i++)
        {
            nuint size;
            fixed (byte* bytes = _hostRequests)
                size = NativeMethods.PollHost(bytes, (nuint)_hostRequests.Length);
            if (size == 0)
                return;
            if (size > Plugins.PluginCodec.MaximumBytes + 16)
                throw new InvalidDataException("Invalid host request size.");
            if (size > (nuint)_hostRequests.Length)
            {
                Array.Resize(ref _hostRequests, (int)size);
                i--;
                continue;
            }
            channels.AcceptHostCall(_hostRequests.AsSpan(0, (int)size));
        }
    }

    private byte[] _hostRequests = new byte[4096];

    private static Plugins.PlatformChannels? s_hostChannels;

    unsafe void Plugins.IPluginTransport.Attach(Plugins.PlatformChannels channels)
    {
        EnsureCompatibleNativeCore();
        Volatile.Write(ref s_hostChannels, channels);
        NativeMethods.RegisterHost(
            (delegate* unmanaged[Cdecl]<
                byte*,
                nuint,
                delegate* unmanaged[Cdecl]<void*, byte*, nuint, void>,
                void*,
                void>)
                &HostHandler
        );
    }

    unsafe void Plugins.IPluginTransport.Detach(Plugins.PlatformChannels channels)
    {
        if (
            !ReferenceEquals(
                Interlocked.CompareExchange(ref s_hostChannels, null, channels),
                channels
            )
        )
            return;
        NativeMethods.RegisterHost(null);
    }

    // Native sync host calls land here on the calling native thread. The reply callback must be
    // invoked exactly once, and no exception may cross the boundary.
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe void HostHandler(
        byte* request,
        nuint length,
        delegate* unmanaged[Cdecl]<void*, byte*, nuint, void> reply,
        void* context
    )
    {
        byte[] result;
        try
        {
            var span = new ReadOnlySpan<byte>(request, checked((int)length));
            result = Volatile.Read(ref s_hostChannels) is { } channels
                ? channels.InvokeHostInline(span)
                : Plugins.PlatformChannels.HostErrorReply(
                    PeekId(span),
                    "missing_callback",
                    "No DotNative application session is running."
                );
        }
        catch (Exception error)
        {
            try
            {
                result = Plugins.PlatformChannels.HostErrorReply(0, "exception", error.Message);
            }
            catch (Exception)
            {
                result = new byte[12];
                result[8] = 1;
            }
        }
        fixed (byte* bytes = result)
            reply(context, bytes, (nuint)result.Length);
    }

    private static long PeekId(ReadOnlySpan<byte> request) =>
        request.Length >= 8
            ? System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(request)
            : 0;

    private byte[] _events = new byte[4096];

    public unsafe void DispatchPendingEvents(RenderHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        EnsureCompatibleNativeCore();
        for (int i = 0; i < 1024; ++i)
        {
            nuint required;
            fixed (byte* pointer = _events)
                required = NativeMethods.PollEvent(pointer, (nuint)_events.Length);
            if (required == 0)
                return;
            if (required > CommandBuffer.MaximumBytes || required < 16)
                throw new InvalidOperationException("Invalid native event length.");
            if (required > (nuint)_events.Length)
            {
                Array.Resize(ref _events, (int)required);
                --i;
                continue;
            }
            DispatchEvent(_events.AsSpan(0, checked((int)required)), host);
        }
    }

    /// <summary>Decode one native event for an alternate transport on its UI dispatcher.</summary>
    public static void DispatchEvent(ReadOnlySpan<byte> data, RenderHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (data.Length < 16 || data.Length > CommandBuffer.MaximumBytes)
            throw new InvalidOperationException("Invalid native event length.");
        uint id = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data);
        var kind = (NativeEventKind)
            System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        float value = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(data[8..]);
        uint length = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data[12..]);
        if (length != data.Length - 16 || !float.IsFinite(value) || !Enum.IsDefined(kind))
            throw new InvalidOperationException("Invalid native event.");
        if (
            kind
                is NativeEventKind.FocusChanged
                    or NativeEventKind.PressedChanged
                    or NativeEventKind.HoverChanged
            && value is not (0 or 1)
        )
            throw new InvalidOperationException("Invalid native interaction state.");
        host.DispatchInput(
            id,
            kind,
            value,
            new System.Text.UTF8Encoding(false, true).GetString(data[16..])
        );
    }

    public unsafe void Flush(ReadOnlySpan<byte> commands)
    {
        if (commands.IsEmpty)
            return;
        EnsureCompatibleNativeCore();
        // Rust borrows exactly commands.Length bytes during this call. Rust must
        // copy strings/properties into owned storage before returning, and must
        // never retain this pointer or let a panic unwind through this boundary.
        int status;
        fixed (byte* pointer = commands)
            status = NativeMethods.Flush(pointer, (nuint)commands.Length);
        if (status != 0)
            throw new NativeEngineException(LastError(), stateUnchanged: status == 1);
        UnusedMemory.ReleaseWhenIdle();
    }

    private static unsafe string LastError()
    {
        var length = NativeMethods.LastError(null, 0);
        if (length == 0)
            return "Native engine failed without a message.";
        var buffer = new byte[checked((int)Math.Min(length, 64 * 1024))];
        fixed (byte* pointer = buffer)
            if (NativeMethods.LastError(pointer, (nuint)buffer.Length) != length)
                return "Native engine failed; message truncated.";
        return System.Text.Encoding.UTF8.GetString(buffer);
    }
}

internal static partial class NativeMethods
{
    [LibraryImport("core", EntryPoint = "dotnative_protocol_version")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint ProtocolVersion();

    [LibraryImport("core", EntryPoint = "dotnative_min_protocol_version")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint MinProtocolVersion();

    [LibraryImport("core", EntryPoint = "dotnative_plugins_reset")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int ResetPlugins();

    [LibraryImport("core", EntryPoint = "dotnative_send_plugin")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static unsafe partial int SendPlugin(byte* bytes, nuint length);

    [LibraryImport("core", EntryPoint = "dotnative_poll_plugin")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static unsafe partial nuint PollPlugin(byte* bytes, nuint length);

    [LibraryImport("core", EntryPoint = "dotnative_poll_host")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static unsafe partial nuint PollHost(byte* bytes, nuint length);

    [LibraryImport("core", EntryPoint = "dotnative_register_host")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static unsafe partial int RegisterHost(
        delegate* unmanaged[Cdecl]<
            byte*,
            nuint,
            delegate* unmanaged[Cdecl]<void*, byte*, nuint, void>,
            void*,
            void> handler
    );

    [LibraryImport("core", EntryPoint = "dotnative_poll_event")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static unsafe partial nuint PollEvent(byte* buffer, nuint capacity);

    [LibraryImport("core", EntryPoint = "dotnative_flush")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static unsafe partial int Flush(byte* buffer, nuint len);

    [LibraryImport("core", EntryPoint = "dotnative_last_error")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static unsafe partial nuint LastError(byte* buffer, nuint capacity);

    [LibraryImport("core", EntryPoint = "dotnative_release_memory")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void ReleaseMemory();

    // Deliberately no SuppressGCTransition: layout/native control work may be long.
    // NativeAOT static hosts must configure direct linking for this import.
}
