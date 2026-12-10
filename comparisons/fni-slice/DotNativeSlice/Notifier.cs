// The app's own state base class. FaliNamIgrac takes Notifier/Selected from the
// DotNative.Composition library; the comparison slice references no library besides the
// framework, so the same small contract is written here as application code (as the MAUI,
// Avalonia and Uno slices write their own view-model bases).
namespace DotNative.Composition;

/// <summary>Watchable store: reading State or Busy during Build subscribes the reader.</summary>
public abstract class Notifier<T> : ReactiveSource
{
    private readonly IUiDispatcher dispatcher;
    private T state;
    private bool busy;

    protected Notifier(IUiDispatcher dispatcher, T state)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        this.dispatcher = dispatcher;
        this.state = state;
    }

    public T State
    {
        get
        {
            TrackRead();
            return state;
        }
    }

    public bool Busy
    {
        get
        {
            TrackRead();
            return busy;
        }
    }

    protected void SetState(T value)
    {
        VerifyCanWrite();
        if (EqualityComparer<T>.Default.Equals(state, value))
            return;
        state = value;
        PublishChange();
    }

    /// <summary>Busy is the lock: a second call while one runs returns default.</summary>
    public async Task<TResult?> RunExclusive<TResult>(Func<Task<TResult?>> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        VerifyCanWrite();
        if (busy)
            return default;
        busy = true;
        PublishChange();
        try
        {
            return await operation();
        }
        finally
        {
            if (dispatcher.CheckAccess())
                Idle();
            else
                dispatcher.Post(Idle);
        }
    }

    public Task RunExclusive(Func<Task> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return RunExclusive(async () =>
        {
            await operation();
            return true;
        });
    }

    /// <summary>A projection whose readers rebuild only when the projected value changes.</summary>
    public Selected<TSelected> Select<TSelected>(Func<T, TSelected> selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        VerifyCanWrite();
        var selected = new Selected<TSelected>(selector(state));
        selected.Bind(Listen(() => selected.Update(selector(state))));
        return selected;
    }

    private void Idle()
    {
        VerifyCanWrite();
        if (!busy)
            return;
        busy = false;
        PublishChange();
    }
}

public sealed class Selected<T> : ReactiveSource, IDisposable
{
    private IDisposable? subscription;
    private T value;
    private bool disposed;

    internal Selected(T value) => this.value = value;

    public T Value
    {
        get
        {
            TrackRead();
            return value;
        }
    }

    internal void Bind(IDisposable source) => subscription = source;

    internal void Update(T next)
    {
        if (disposed)
            return;
        VerifyCanWrite();
        if (EqualityComparer<T>.Default.Equals(value, next))
            return;
        value = next;
        PublishChange();
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        subscription?.Dispose();
        subscription = null;
    }
}
