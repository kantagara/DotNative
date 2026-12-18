using System.Buffers.Binary;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace DotNative.Development;

/// <summary>
/// Host side of the preview handshake (see native/core/src/dev_host.rs). With a
/// per-launch token both peers prove knowledge of it via HMAC-SHA-256 over fresh
/// nonces before any UI or plugin traffic is accepted; the token itself never
/// crosses the socket and is never logged.
/// </summary>
internal static class PreviewAuthentication
{
    public const string TokenVariable = "DOTNATIVE_PREVIEW_TOKEN";

    // Same value as native crate::protocol::PROTOCOL_VERSION.
    public const uint ProtocolVersion = DotNative.CommandBuffer.ProtocolVersion;

    private const uint KindHello = 1,
        KindAuthHello = 10,
        KindChallenge = 11,
        KindResponse = 12,
        KindReject = 13;
    private const uint RejectVersion = 1,
        RejectAuthentication = 2,
        RejectHostWithoutToken = 3;

    private static ReadOnlySpan<byte> Magic => "DNPV"u8;
    private static ReadOnlySpan<byte> HostLabel => "DotNative preview host\0"u8;
    private static ReadOnlySpan<byte> RendererLabel => "DotNative preview renderer\0"u8;

    /// <summary>
    /// Reads the token and removes it from this process's environment so app
    /// code and child processes cannot observe it.
    /// </summary>
    public static byte[]? TakeToken()
    {
        var value = Environment.GetEnvironmentVariable(TokenVariable);
        Environment.SetEnvironmentVariable(TokenVariable, null);
        return ParseToken(value);
    }

    public static byte[]? ParseToken(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return null;
        value = value.Trim();
        if (
            value.Length is < 32 or > 128
            || value.Length % 2 != 0
            || !value.All(char.IsAsciiHexDigit)
        )
            throw new ArgumentException($"{TokenVariable} must be 32-128 hexadecimal characters.");
        return Convert.FromHexString(value);
    }

    /// <summary>
    /// Authenticates the renderer (when a key is configured) and returns its
    /// application hello packet. Throws with a diagnostic message on rejection.
    /// </summary>
    public static (uint Kind, byte[] Body) Accept(Stream stream, byte[]? key)
    {
        var first = ReadSmall(stream, 64);
        if (key is null)
        {
            if (first.Kind == KindAuthHello)
            {
                Reject(stream, RejectHostWithoutToken);
                throw new InvalidDataException(
                    $"Renderer requires authentication, but this host was started without {TokenVariable}."
                );
            }
            return first;
        }
        if (first.Kind == KindHello)
        {
            Reject(stream, RejectAuthentication);
            throw new InvalidDataException(
                $"Renderer did not authenticate; launch it with the same {TokenVariable} as this host (use `dotnative run`)."
            );
        }
        var hello = first.Body;
        if (
            first.Kind != KindAuthHello
            || hello.Length != 40
            || !hello.AsSpan(0, 4).SequenceEqual(Magic)
        )
            throw new InvalidDataException("Peer is not a DotNative preview renderer.");
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(hello.AsSpan(4));
        if (version != ProtocolVersion)
        {
            Reject(stream, RejectVersion);
            throw new InvalidDataException(
                $"Preview protocol version mismatch: renderer {version}, host {ProtocolVersion}. Rebuild both from the same SDK."
            );
        }
        var versionBytes = hello.AsSpan(4, 4);
        var rendererNonce = hello.AsSpan(8, 32);
        Span<byte> hostNonce = stackalloc byte[32];
        RandomNumberGenerator.Fill(hostNonce);

        var challenge = new byte[68];
        versionBytes.CopyTo(challenge);
        hostNonce.CopyTo(challenge.AsSpan(4));
        HMACSHA256.HashData(
            key,
            Concat(HostLabel, versionBytes, rendererNonce, hostNonce),
            challenge.AsSpan(36)
        );
        Write(stream, KindChallenge, challenge);

        var response = ReadSmall(stream, 32);
        Span<byte> expected = stackalloc byte[32];
        HMACSHA256.HashData(
            key,
            Concat(RendererLabel, versionBytes, hostNonce, rendererNonce),
            expected
        );
        if (
            response.Kind != KindResponse
            || response.Body.Length != 32
            || !CryptographicOperations.FixedTimeEquals(response.Body, expected)
        )
        {
            Reject(stream, RejectAuthentication);
            throw new InvalidDataException(
                "Renderer authentication failed: it does not hold this launch's preview token."
            );
        }
        return ReadSmall(stream, 64);
    }

    private static byte[] Concat(
        ReadOnlySpan<byte> a,
        ReadOnlySpan<byte> b,
        ReadOnlySpan<byte> c,
        ReadOnlySpan<byte> d
    )
    {
        var bytes = new byte[a.Length + b.Length + c.Length + d.Length];
        a.CopyTo(bytes);
        b.CopyTo(bytes.AsSpan(a.Length));
        c.CopyTo(bytes.AsSpan(a.Length + b.Length));
        d.CopyTo(bytes.AsSpan(a.Length + b.Length + c.Length));
        return bytes;
    }

    private static void Reject(Stream stream, uint reason)
    {
        Span<byte> body = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(body, reason);
        BinaryPrimitives.WriteUInt32LittleEndian(body[4..], ProtocolVersion);
        try
        {
            Write(stream, KindReject, body);
        }
        catch (Exception error) when (error is IOException or SocketException) { }
    }

    private static void Write(Stream stream, uint kind, ReadOnlySpan<byte> body)
    {
        Span<byte> header = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(header, kind);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], (uint)body.Length);
        stream.Write(header);
        stream.Write(body);
    }

    // Unauthenticated peers may only send small frames before the handshake.
    private static (uint Kind, byte[] Body) ReadSmall(Stream stream, int limit)
    {
        Span<byte> header = stackalloc byte[8];
        stream.ReadExactly(header);
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        if (length > limit)
            throw new InvalidDataException("Preview handshake frame exceeds the size limit.");
        var body = new byte[(int)length];
        stream.ReadExactly(body);
        return (BinaryPrimitives.ReadUInt32LittleEndian(header), body);
    }
}
