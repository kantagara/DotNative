namespace DotNative;

/// <summary>
/// Returns memory to the system once the UI has been quiet after a burst of updates. Garbage and
/// freed pages otherwise stay with the application until the next burst, which may never come.
/// </summary>
internal sealed class IdleMemory(TimeProvider time, Func<long> allocatedBytes, Action release)
{
    internal static readonly TimeSpan Quiet = TimeSpan.FromSeconds(2);

    /// <summary>Managed allocations below this leave too little behind to be worth a collection.</summary>
    internal const long Worthwhile = 4 * 1024 * 1024;

    private readonly Lock _gate = new();
    private ITimer? _timer;
    private bool _waiting;
    private long _lastUpdate;
    private long _allocatedAtRelease;

    /// <summary>Whether no update came for a while. Any thread.</summary>
    public bool IsQuiet
    {
        get
        {
            lock (_gate)
                return time.GetElapsedTime(_lastUpdate) >= Quiet;
        }
    }

    /// <summary>The UI changed. Cheap enough for every frame; any thread.</summary>
    public void Updated()
    {
        lock (_gate)
        {
            _lastUpdate = time.GetTimestamp();
            if (_waiting || allocatedBytes() - _allocatedAtRelease < Worthwhile)
                return;
            _waiting = true;
            Wait(Quiet);
        }
    }

    // Runs on a pool thread, so a collection does not take time from the UI thread's frame.
    private void Check()
    {
        lock (_gate)
        {
            var remaining = Quiet - time.GetElapsedTime(_lastUpdate);
            if (remaining > TimeSpan.Zero)
            {
                Wait(remaining);
                return;
            }
            _waiting = false;
            _allocatedAtRelease = allocatedBytes();
        }
        release();
    }

    private void Wait(TimeSpan delay)
    {
        _timer ??= time.CreateTimer(
            _ => Check(),
            null,
            Timeout.InfiniteTimeSpan,
            Timeout.InfiniteTimeSpan
        );
        _timer.Change(delay, Timeout.InfiniteTimeSpan);
    }
}
