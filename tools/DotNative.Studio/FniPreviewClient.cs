using System.Diagnostics;
using System.Threading.Channels;

namespace DotNative.Studio;

// One outstanding render plus the most recent seek. Slow frames never queue
// the rest of an animation behind them.
internal sealed class FniPreviewClient : IDisposable
{
    private readonly Channel<float> seeks = Channel.CreateBounded<float>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest }
    );
    private readonly CancellationTokenSource lifetime = new();
    private float requested = float.NaN;

    internal static string? Scene(string? project, string? file, string controller) =>
        Path.GetFileName(project) != "FaliNamIgrac.csproj"
            ? null
            : (file?.Replace('\\', '/'), controller) switch
            {
                ("Features/GameEditor/GameSavedPopup.cs", "entrance") => "saved",
                ("Features/Auth/Ui/LoginPlayer.cs", "ui.LoginAnimation") => "login",
                ("Features/Auth/Ui/AuthLoadingGate.cs", "fade") => "fade",
                ("Features/Landing/Ui/OrbitPlayer.cs", "ui.OrbitAnimation") => "orbit",
                ("Core/Ui/RouteHost.cs", "pageAnimation") => "route",
                _ => null,
            };

    public FniPreviewClient(
        string scene,
        IUiDispatcher dispatcher,
        Action<FniPreviewClient, ImageSource?> receive
    )
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await Render(
                    scene,
                    frame => dispatcher.Post(() => receive(this, frame)),
                    lifetime.Token
                );
            }
            catch (Exception ex) when (!lifetime.IsCancellationRequested)
            {
                Console.Error.WriteLine($"FNI preview: {ex.Message}");
                dispatcher.Post(() => receive(this, null));
            }
            catch (OperationCanceledException) { }
        });
    }

    public void Seek(float value)
    {
        if (value == requested)
            return;
        requested = value;
        seeks.Writer.TryWrite(value);
    }

    internal static string Folder()
    {
        var directory = Path.GetDirectoryName(Environment.ProcessPath)!;
        return OperatingSystem.IsMacOS()
            ? Path.GetFullPath(Path.Combine(directory, "..", "Resources", "FniPreview"))
            : Path.Combine(directory, "FniPreview");
    }

    private async Task Render(string scene, Action<ImageSource> deliver, CancellationToken stop)
    {
        var folder = Folder();
        var executable = Path.Combine(
            folder,
            OperatingSystem.IsWindows() ? "DotNative.FniPreview.exe" : "DotNative.FniPreview"
        );
        var info = new ProcessStartInfo(executable)
        {
            ArgumentList = { scene },
            WorkingDirectory = folder,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
        };
        info.Environment.Remove("DOTNATIVE_STUDIO_KEY");
        info.Environment.Remove("DOTNATIVE_INSPECT");
        stop.ThrowIfCancellationRequested();
        using var process =
            Process.Start(info) ?? throw new IOException("Cannot start FNI preview.");
        try
        {
            var input = process.StandardInput.BaseStream;
            var output = process.StandardOutput.BaseStream;
            var header = new byte[4];
            await foreach (var value in seeks.Reader.ReadAllAsync(stop))
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                await input.WriteAsync(BitConverter.GetBytes(value), timeout.Token);
                await input.FlushAsync(timeout.Token);
                await output.ReadExactlyAsync(header, timeout.Token);
                var count = BitConverter.ToInt32(header);
                if (count is < 24 or > 2097152)
                    throw new InvalidDataException("Bad frame length.");
                var bytes = new byte[count];
                await output.ReadExactlyAsync(bytes, timeout.Token);
                if (!bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
                    throw new InvalidDataException("Expected PNG frame.");
                deliver(ImageSource.FromBytes(bytes));
            }
        }
        finally
        {
            if (!process.HasExited)
                process.Kill();
            await process.WaitForExitAsync();
        }
    }

    public void Dispose()
    {
        seeks.Writer.TryComplete();
        lifetime.Cancel();
    }
}
