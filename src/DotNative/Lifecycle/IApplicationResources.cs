namespace DotNative;

public enum MemoryPressureLevel
{
    Warning,
    Critical,
}

/// <summary>Session-scoped cache notifications and best-effort work while backgrounded.</summary>
public interface IApplicationResources
{
    event Action<MemoryPressureLevel>? MemoryPressure;

    /// <summary>
    /// Start on the UI thread during Background. Work runs on the thread pool.
    /// The token expires on timeout, foreground, critical pressure or shutdown.
    /// No OS execution time is reserved. The caller owns the returned task.
    /// </summary>
    Task RunWhileBackgroundedAsync(
        Func<CancellationToken, Task> work,
        TimeSpan timeout,
        CancellationToken cancellationToken = default
    );
}
