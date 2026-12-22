using DotNative.Hosting;

namespace DotNative;

public sealed partial class Navigator
{
    private CheckpointObserver? _checkpoints;

    /// <summary>Start after launch routing on the UI thread. Saves settled route prefixes and
    /// retries failed saves on activity changes. Await disposal on logout before deleting data.
    /// The error callback runs on the UI thread and must not throw.</summary>
    public IAsyncDisposable ObserveCheckpoints(
        IApplicationLifecycle lifecycle,
        INavigationStateStore store,
        string accountId,
        Action<Exception> onError
    )
    {
        VerifyNavigationAccess();
        ArgumentNullException.ThrowIfNull(lifecycle);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        ArgumentNullException.ThrowIfNull(onError);
        if (_checkpoints is not null)
            throw new InvalidOperationException("Dispose the previous checkpoint observer first.");
        var observer = new CheckpointObserver(
            this,
            lifecycle,
            store,
            accountId,
            onError,
            dispatcher
        );
        _checkpoints = observer;
        lifecycle.Changed += observer.ActivityChanged;
        observer.Capture();
        return observer;
    }

    private sealed class CheckpointObserver(
        Navigator owner,
        IApplicationLifecycle lifecycle,
        INavigationStateStore store,
        string accountId,
        Action<Exception> onError,
        IUiDispatcher ui
    ) : IAsyncDisposable
    {
        private readonly DispatcherSynchronizationContext _context = new(ui);
        private string[]? _saved;
        private string[]? _latest;
        private TaskCompletionSource? _writing;
        private bool _closed;
        private bool _requested;

        internal void Capture()
        {
            if (_closed || owner._disposed || owner.Busy)
                return;
            // An uninitialized host must not erase a pending launch record.
            if (_latest is null && owner._entries.Count == 0)
                return;
            _latest = [.. owner.SaveState()];
            RequestWrite();
        }

        internal void ActivityChanged(ApplicationActivity activity)
        {
            // During gestures and guards only the last committed stack is safe.
            if (!_closed && _latest is not null)
                RequestWrite();
        }

        private void RequestWrite()
        {
            _requested = true;
            if (_writing is not null)
                return;
            var completion = _writing = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _context.Run(() => _ = DrainAsync(completion));
        }

        private async Task DrainAsync(TaskCompletionSource completion)
        {
            try
            {
                while (_requested)
                {
                    _requested = false;
                    var routes = _latest!;
                    if (_saved is not null && routes.SequenceEqual(_saved))
                        continue;
                    try
                    {
                        var snapshot =
                            routes.Length == 0
                                ? null
                                : new NavigationSnapshot(
                                    NavigationSnapshot.CurrentVersion,
                                    accountId,
                                    [.. routes]
                                );
                        await store.WriteAsync(accountId, snapshot, CancellationToken.None);
                        _saved = routes;
                    }
                    catch (Exception error)
                    {
                        // A failed replacement may already have reached disk.
                        _saved = null;
                        try
                        {
                            onError(error);
                        }
                        catch (Exception callbackError)
                        {
                            ui.Post(() =>
                                throw new InvalidOperationException(
                                    "Checkpoint error handler failed.",
                                    callbackError
                                )
                            );
                        }
                    }
                }
            }
            finally
            {
                _writing = null;
                if (_closed)
                    owner._checkpoints = null;
                completion.TrySetResult();
            }
        }

        public ValueTask DisposeAsync()
        {
            if (!ui.CheckAccess())
                throw new InvalidOperationException(
                    "Dispose checkpoint observation on the UI thread."
                );
            if (!_closed)
            {
                _closed = true;
                lifecycle.Changed -= ActivityChanged;
                if (_writing is null)
                    owner._checkpoints = null;
            }
            return _writing is null ? default : new(_writing.Task);
        }
    }
}
