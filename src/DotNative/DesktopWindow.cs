using DotNative.Hosting;
using DotNative.Plugins;

namespace DotNative;

/// <summary>Title and minimum size of the primary desktop window in logical units.
/// Zero removes the application minimum on that axis.</summary>
public sealed record DesktopWindowOptions
{
    public DesktopWindowOptions(string title, int minimumWidth = 0, int minimumHeight = 0)
    {
        ArgumentNullException.ThrowIfNull(title);
        if (title.Contains('\0') || title.Length > 4096)
            throw new ArgumentException(
                "Expected up to 4096 characters without NUL.",
                nameof(title)
            );
        if (minimumWidth is < 0 or > 32767)
            throw new ArgumentOutOfRangeException(nameof(minimumWidth));
        if (minimumHeight is < 0 or > 32767)
            throw new ArgumentOutOfRangeException(nameof(minimumHeight));
        Title = title;
        MinimumWidth = minimumWidth;
        MinimumHeight = minimumHeight;
    }

    /// <summary>Return true to close or false to stay open. Repeated requests are
    /// suppressed until this UI-thread callback completes.</summary>
    public Func<CancellationToken, Task<bool>>? CanCloseAsync { get; init; }

    public string Title { get; }
    public int MinimumWidth { get; }
    public int MinimumHeight { get; }
}

// The UI dispatcher serializes commits and completions. Send only the newest
// state if several renders happen before the platform acknowledges an update.
internal sealed class DesktopWindowHost(
    MethodChannel channel,
    DispatcherSynchronizationContext context,
    CancellationToken stopping
)
{
    private DesktopWindowOptions? requested,
        applied;
    private bool scheduled;
    private bool listening;

    private async Task ListenAsync()
    {
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                await channel.InvokeAsync("nextClose", null, stopping);
                if (stopping.IsCancellationRequested)
                    return;
                try
                {
                    if (requested?.CanCloseAsync is { } decide && !await decide(stopping))
                        continue;
                }
                catch (Exception error) when (!stopping.IsCancellationRequested)
                {
                    Console.Error.WriteLine($"Window close cancelled: {error}");
                    continue;
                }
                if (!stopping.IsCancellationRequested)
                    await channel.InvokeAsync("allowClose", null, stopping);
                return;
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Window close listener stopped: {error}");
        }
    }

    internal void Commit(DesktopWindowOptions options)
    {
        requested = options;
        if (!listening && options.CanCloseAsync != null && !stopping.IsCancellationRequested)
        {
            listening = true;
            context.Post(state => _ = ListenAsync(), null);
        }
        if (scheduled || stopping.IsCancellationRequested || applied == requested)
            return;
        scheduled = true;
        context.Post(state => _ = ApplyAsync(), null);
    }

    private async Task ApplyAsync()
    {
        try
        {
            while (requested is { } next && next != applied && !stopping.IsCancellationRequested)
            {
                await channel.InvokeAsync(
                    "configure",
                    new Dictionary<string, object?>
                    {
                        ["title"] = next.Title,
                        ["minimumWidth"] = (long)next.MinimumWidth,
                        ["minimumHeight"] = (long)next.MinimumHeight,
                    },
                    stopping
                );
                applied = next;
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Could not update desktop window: {error}");
        }
        finally
        {
            scheduled = false;
        }
    }
}
