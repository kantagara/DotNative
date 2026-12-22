namespace DotNative;

public enum ApplicationActivity
{
    Active = 0,
    Inactive = 1,
    Background = 2,
    Stopping = 3,
}

public interface IApplicationLifecycle
{
    ApplicationActivity Activity { get; }
    event Action<ApplicationActivity>? Changed;
}

// Transitions arrive from the platform runner, never from a frame counter.
// Reading Activity during Build participates in normal reactive tracking.
internal sealed class ApplicationLifecycle
    : ReactiveSource,
        IApplicationLifecycle,
        IApplicationResources
{
    private ApplicationActivity _activity = ApplicationActivity.Inactive;
    public ApplicationActivity Activity
    {
        get
        {
            TrackRead();
            return _activity;
        }
    }
    public event Action<ApplicationActivity>? Changed;

    private CancellationTokenSource? _background;
    public event Action<MemoryPressureLevel>? MemoryPressure;

    public async Task RunWhileBackgroundedAsync(
        Func<CancellationToken, Task> work,
        TimeSpan timeout,
        CancellationToken cancellationToken = default
    )
    {
        VerifyCanWrite();
        ArgumentNullException.ThrowIfNull(work);
        if (timeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeout));
        if (_background is null)
            throw new InvalidOperationException("No active background work window.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(
            _background.Token,
            cancellationToken
        );
        limit.CancelAfter(timeout);
        await Task.Run(() => work(limit.Token), limit.Token).ConfigureAwait(false);
    }

    private Exception? Expire()
    {
        using var previous = _background;
        _background = null;
        try
        {
            previous?.Cancel();
            return null;
        }
        catch (AggregateException error)
        {
            // Cancellation ran every callback. Report failures after notifying
            // observers so the UI cannot stay stuck in the previous activity.
            return error;
        }
    }

    internal void ReportPressure(MemoryPressureLevel level)
    {
        VerifyCanWrite();
        if (_activity == ApplicationActivity.Stopping)
            return;
        var error = level == MemoryPressureLevel.Critical ? Expire() : null;
        Notify(MemoryPressure, level, error);
    }

    internal void Transition(ApplicationActivity activity)
    {
        VerifyCanWrite();
        if (!Enum.IsDefined(activity))
            throw new ArgumentOutOfRangeException(nameof(activity));
        if (_activity == ApplicationActivity.Stopping || _activity == activity)
            return;
        _activity = activity;
        Exception? error = null;
        if (activity == ApplicationActivity.Background)
            _background = new CancellationTokenSource();
        else
            error = Expire();
        PublishChange();
        Notify(Changed, activity, error);
    }

    private static void Notify<T>(Action<T>? listeners, T value, Exception? first)
    {
        List<Exception>? failures = null;
        foreach (var listener in Delegate.EnumerateInvocationList(listeners))
        {
            try
            {
                listener(value);
            }
            catch (Exception error)
            {
                if (first is null)
                    first = error;
                else
                    (failures ??= [first]).Add(error);
            }
        }
        if (failures is not null)
            throw new AggregateException(failures);
        if (first is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(first);
    }
}
