using System.Buffers.Binary;
using DotNative;

internal static class ProtocolVersionTests
{
    public static void Run()
    {
        Check(CommandBuffer.ProtocolVersion == 3);
        var buffer = new CommandBuffer();
        buffer.SetViewport(1, 1);
        Check(
            BinaryPrimitives.ReadUInt16LittleEndian(buffer.WrittenSpan[4..])
                == CommandBuffer.ProtocolVersion
        );

        // Accepted: native range [minimum, native] contains the managed version.
        NativeTransport.ValidateNativeProtocol(2, 2, 1);
        NativeTransport.ValidateNativeProtocol(2, 3, 2);
        NativeTransport.ValidateNativeProtocol(2, 2, 2);

        // Older native core (e.g. a pre-v2 core that lacks the version exports).
        var older = Mismatch(2, 1, 1);
        Check(older.ManagedVersion == 2 && older.NativeVersion == 1);
        Check(older.Message.Contains("writes protocol v2", StringComparison.Ordinal));
        Check(older.Message.Contains("speaks v1", StringComparison.Ordinal));
        Check(older.Message.Contains("update the native core", StringComparison.Ordinal));

        // Newer native core that dropped support for this managed version.
        var newer = Mismatch(2, 4, 3);
        Check(newer.NativeMinimumVersion == 3);
        Check(newer.Message.Contains("accepts v3..v4", StringComparison.Ordinal));
        Check(newer.Message.Contains("update the managed DotNative", StringComparison.Ordinal));
    }

    private static NativeProtocolMismatchException Mismatch(uint managed, uint native, uint min)
    {
        try
        {
            NativeTransport.ValidateNativeProtocol(managed, native, min);
        }
        catch (NativeProtocolMismatchException e)
        {
            return e;
        }
        throw new Exception("Expected a protocol mismatch.");
    }

    private static void Check(bool condition)
    {
        if (!condition)
            throw new Exception("Protocol version check failed.");
    }
}
