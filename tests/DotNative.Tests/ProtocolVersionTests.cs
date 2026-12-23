using System.Buffers.Binary;
using DotNative;

internal static class ProtocolVersionTests
{
    public static void Run()
    {
        CommandsBelongToThisVersion();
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

    // A core rejects commands it does not know, so an app must find out at startup that its core
    // is older. When this fails, raise the version on both sides as docs/protocol.md describes.
    private static void CommandsBelongToThisVersion()
    {
        Check(CommandBuffer.ProtocolVersion == 4);
        var commands = Enum.GetValues<OpCode>().Select(code => (int)code).Order();
        IEnumerable<int> version4 =
        [
            .. Enumerable.Range(1, 42),
            .. Enumerable.Range(50, 4),
            .. Enumerable.Range(55, 2),
            .. Enumerable.Range(60, 3),
            .. Enumerable.Range(65, 9),
            .. Enumerable.Range(75, 2),
        ];
        Check(commands.SequenceEqual(version4));
        // The first release with SetScrollAnchor does not start with the core of an earlier one.
        Check(
            Mismatch(4, 3, 1).Message.Contains("update the native core", StringComparison.Ordinal)
        );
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
