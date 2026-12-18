using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text.Json;
using DotNative.Hosting;
using DotNative.Tooling;

namespace DotNative.Development;

internal sealed class PreviewInspection(
    PreviewDispatcher dispatcher,
    ApplicationSession session,
    PreviewTransport transport,
    NativePlatform platform
)
{
    private sealed record Pending(long Nonce, TaskCompletionSource<byte[]> Reply);

    private volatile Pending? pending;
    private long sequence;
    private readonly string sessionId = Guid.NewGuid().ToString("N");

    internal static PreviewInspection? Start(
        PreviewDispatcher dispatcher,
        ApplicationSession session,
        PreviewTransport transport,
        NativePlatform platform,
        CancellationToken stop
    )
    {
        if (
            InspectionProtocol.Endpoint(
                Environment.GetEnvironmentVariable("DotNativePreviewAppProject")
            )
            is not { } name
        )
            return null;
        var inspector = new PreviewInspection(dispatcher, session, transport, platform);
        _ = Task.Run(() => inspector.Serve(name, stop));
        return inspector;
    }

    internal void Receive(byte[] bytes)
    {
        if (
            bytes.Length >= 8
            && pending is { } request
            && BinaryPrimitives.ReadInt64LittleEndian(bytes) == request.Nonce
        )
            request.Reply.TrySetResult(bytes);
    }

    private async Task Serve(string name, CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                await using var pipe = new NamedPipeServerStream(
                    name,
                    PipeDirection.Out,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous
                );
                await pipe.WaitForConnectionAsync(stop);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                try
                {
                    var data = await Capture(timeout.Token);
                    if (data.Length <= InspectionProtocol.MaxBytes)
                        await pipe.WriteAsync(data, timeout.Token);
                }
                catch (Exception ex)
                    when (ex
                            is IOException
                                or InvalidOperationException
                                or OperationCanceledException
                                or ArgumentException
                                or InvalidDataException
                    )
                {
                    // A slow reader, unmounted app or incomplete frame affects just this connection.
                }
                finally
                {
                    pending = null;
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Preview inspection stopped ({ex.GetType().Name}).");
        }
    }

    private async Task<byte[]> Capture(CancellationToken token)
    {
        var request = new Pending(
            ++sequence,
            new(TaskCreationOptions.RunContinuationsAsynchronously)
        );
        pending = request;
        var managed = new TaskCompletionSource<(long, List<InspectionNode>)>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        dispatcher.Post(() =>
        {
            if (token.IsCancellationRequested)
                return;
            try
            {
                var host = session.MountedHost ?? throw new InvalidOperationException();
                // No UI work can be interleaved between this snapshot and its renderer command.
                managed.SetResult((host.AccessibilityRevision, host.CaptureInspection()));
                transport.RequestGeometry(request.Nonce);
            }
            catch (Exception ex)
            {
                managed.TrySetException(ex);
                request.Reply.TrySetCanceled();
            }
        });
        var (revision, nodes) = await managed.Task.WaitAsync(token);
        byte[] bytes = await request.Reply.Task.WaitAsync(token);
        var end = bytes.Length;
        uint? selected = null;
        // A desktop renderer can append the picked ID to the complete frame records.
        if (
            end >= 12
            && (end - 8) % 20 == 4
            && platform is NativePlatform.MacOS or NativePlatform.Linux or NativePlatform.Windows
        )
        {
            end -= 4;
            selected = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(end));
        }
        if (end < 8 || (end - 8) % 20 != 0 || end > 8 + 8192 * 20)
            throw new InvalidDataException();
        var frames = new Dictionary<uint, LayoutBox>();
        float Read(int i) => BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(i));
        for (int i = 8; i < end; i += 20)
            frames.Add(
                BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i)),
                new(Read(i + 4), Read(i + 8), Read(i + 12), Read(i + 16))
            );
        var result = nodes
            .Select(n => new PreviewNode(
                n.Id,
                n.Parent,
                n.Order,
                n.Kind,
                n.Owner,
                n.Padding,
                n.Spacing,
                n.CornerRadius,
                n.ZIndex,
                frames.GetValueOrDefault(n.Id) ?? throw new InvalidDataException(),
                n.Source is { } origin
                    ? new PreviewSource(origin.File, origin.Line, origin.Member)
                    : null
            ))
            .ToArray();
        var hash = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(result));
        return JsonSerializer.SerializeToUtf8Bytes(
            new PreviewSnapshot(
                sessionId,
                platform.ToString(),
                revision + "-" + Convert.ToHexString(hash, 0, 8),
                result,
                result.Any(n => n.Id == selected) ? selected : null
            )
        );
    }
}
