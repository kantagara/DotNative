using System.IO.Pipes;
using System.Text.Json;

namespace DotNative.Tooling;

public sealed class PreviewInspector
{
    private readonly string endpoint;

    private PreviewInspector(string name) => endpoint = name;

    public static PreviewInspector? ForProject(string project) =>
        InspectionProtocol.Endpoint(ProjectDiscovery.Resolve(project)) is { } name
            ? new(name)
            : null;

    public async Task<PreviewSnapshot> CaptureAsync(CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        await using var pipe = new NamedPipeClientStream(
            ".",
            endpoint,
            PipeDirection.In,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly
        );
        await pipe.ConnectAsync(timeout.Token);
        using var data = new MemoryStream();
        var buffer = new byte[16384];
        while (await pipe.ReadAsync(buffer, timeout.Token) is int count && count > 0)
        {
            if (data.Length + count > InspectionProtocol.MaxBytes)
                throw new InvalidDataException();
            data.Write(buffer, 0, count);
        }
        if (
            JsonSerializer.Deserialize<PreviewSnapshot>(
                data.GetBuffer().AsSpan(0, (int)data.Length),
                StudioJson.Default.PreviewSnapshot
            )
            is not { Nodes.Length: > 0 and <= 8192 } result
        )
            throw new InvalidDataException();
        return result;
    }
}
