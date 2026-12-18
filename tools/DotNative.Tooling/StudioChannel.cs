using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DotNative.Tooling;

public sealed record StudioRequest(
    string Operation,
    string? Session = null,
    long? Version = null,
    string? Property = null,
    int? Value = null,
    string? ProposalId = null
);

public sealed record StudioReply(
    string Status,
    string Session,
    long Version,
    string? Property = null,
    int? Value = null,
    int? Line = null,
    string? Before = null,
    string? After = null,
    string? ProposalId = null,
    DateTimeOffset? Expires = null
);

// One request per connection. Sign both directions with different domains and a
// fresh challenge from each peer. Never send the key or an arbitrary file path.
public sealed class StudioChannel
{
    private readonly string name;
    private readonly byte[] key;

    private StudioChannel(string file, byte[] secret)
    {
        key = HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes("DotNative.Studio/v1/" + file));
        name = "dn-edit-" + Convert.ToHexString(SHA256.HashData(key), 0, 16);
    }

    public static StudioChannel? ForProject(string file)
    {
        var token = Environment.GetEnvironmentVariable("DOTNATIVE_STUDIO_KEY");
        if (token is not { Length: 64 } || !token.All(char.IsAsciiHexDigit))
            return null;
        return new(ProjectDiscovery.Resolve(file), Convert.FromHexString(token));
    }

    private async Task Send<T>(
        Stream stream,
        T message,
        byte[] challenge,
        byte direction,
        CancellationToken token
    )
    {
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(message, typeof(T), StudioJson.Default);
        if (data.Length > 8192)
            throw new InvalidDataException();
        byte[] frame = new byte[4 + data.Length + 32];
        BinaryPrimitives.WriteInt32LittleEndian(frame, data.Length);
        data.CopyTo(frame, 4);
        HMACSHA256
            .HashData(key.AsSpan(), [direction, .. challenge, .. data])
            .CopyTo(frame, 4 + data.Length);
        await stream.WriteAsync(frame, token);
    }

    private async Task<T> Receive<T>(
        Stream stream,
        byte[] challenge,
        byte direction,
        CancellationToken token
    )
        where T : class
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header, token);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is < 1 or > 8192)
            throw new InvalidDataException();
        byte[] data = new byte[length],
            tag = new byte[32];
        await stream.ReadExactlyAsync(data, token);
        await stream.ReadExactlyAsync(tag, token);
        if (
            !CryptographicOperations.FixedTimeEquals(
                tag,
                HMACSHA256.HashData(key.AsSpan(), [direction, .. challenge, .. data])
            )
        )
            throw new InvalidDataException();
        return JsonSerializer.Deserialize(data, typeof(T), StudioJson.Default) as T
            ?? throw new InvalidDataException();
    }

    private static async Task<byte[]> Challenge(Stream stream, bool server, CancellationToken token)
    {
        var nonce = new byte[64];
        RandomNumberGenerator.Fill(nonce.AsSpan(server ? 0 : 32, 32));
        if (server)
            await stream.WriteAsync(nonce.AsMemory(0, 32), token);
        await stream.ReadExactlyAsync(nonce.AsMemory(server ? 32 : 0, 32), token);
        if (!server)
            await stream.WriteAsync(nonce.AsMemory(32, 32), token);
        return nonce;
    }

    public async Task<StudioReply> CallAsync(StudioRequest request, CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        var token = timeout.Token;
        await using var pipe = new NamedPipeClientStream(
            ".",
            name,
            PipeDirection.InOut,
            PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous
        );
        await pipe.ConnectAsync(token);
        var challenge = await Challenge(pipe, false, token);
        await Send(pipe, request, challenge, 1, token);
        return await Receive<StudioReply>(pipe, challenge, 2, token);
    }

    public async Task ServeAsync(
        Func<StudioRequest, CancellationToken, Task<StudioReply>> dispatch,
        CancellationToken stop
    )
    {
        while (!stop.IsCancellationRequested)
        {
            await using var pipe = new NamedPipeServerStream(
                name,
                PipeDirection.InOut,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous
            );
            await pipe.WaitForConnectionAsync(stop);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            var token = timeout.Token;
            try
            {
                var challenge = await Challenge(pipe, true, token);
                var request = await Receive<StudioRequest>(pipe, challenge, 1, token);
                var reply = await dispatch(request, token);
                await Send(pipe, reply, challenge, 2, token);
            }
            catch (Exception e)
                when (e
                        is IOException
                            or JsonException
                            or InvalidDataException
                            or OperationCanceledException
                )
            {
                // Discard a malformed, disconnected or timed-out peer.
            }
        }
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(StudioRequest))]
[System.Text.Json.Serialization.JsonSerializable(typeof(StudioReply))]
[System.Text.Json.Serialization.JsonSerializable(typeof(PreviewSnapshot))]
internal partial class StudioJson : System.Text.Json.Serialization.JsonSerializerContext;
