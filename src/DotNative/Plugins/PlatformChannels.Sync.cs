using System.Diagnostics;
using System.Globalization;

namespace DotNative.Plugins;

public sealed partial class PlatformChannels
{
    private long _syncTimeoutTicks = TimeSpan.FromSeconds(10).Ticks;
    private volatile bool _remoteObserved;
    private AutoResetEvent? _uiWaiter;

    /// <summary>
    /// Upper bound for a synchronous call whose reply crosses threads or a network
    /// (default 10 s). <see cref="Timeout.InfiniteTimeSpan"/> disables the bound.
    /// </summary>
    public TimeSpan SyncTimeout
    {
        get => new(Interlocked.Read(ref _syncTimeoutTicks));
        set
        {
            if (value != Timeout.InfiniteTimeSpan && value <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(value));
            Interlocked.Exchange(ref _syncTimeoutTicks, value.Ticks);
        }
    }

    /// <summary>
    /// Calls a native method and returns its result before returning. On the UI thread an
    /// in-process native handler runs inline and never blocks; a remote transport blocks the
    /// UI thread (servicing sync host calls) up to <see cref="SyncTimeout"/>. Other threads
    /// post the send to the UI dispatcher and wait.
    /// </summary>
    internal object? InvokeSync(ChannelId channel, string method, object? arguments)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentException.ThrowIfNullOrEmpty(method);
        var sender =
            transport
            ?? throw new PluginException("unavailable", "This host does not support plugins.");
        var payload = PluginCodec.Encode(
            new Dictionary<string, object?> { ["method"] = method, ["arguments"] = arguments }
        );
        var id = Interlocked.Increment(ref _nextId);
        if (id <= 0)
            throw new InvalidOperationException("Plugin request ID exhausted.");
        var completion = new TaskCompletionSource<object?>();
        if (!_slots.Wait(0))
            throw new PluginException("busy", "Too many pending plugin calls.");
        _pending.TryAdd(id, completion);
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
                DisposePending();
            else if (dispatcher.CheckAccess())
                RunSyncOnUiThread(sender, id, channel, method, payload, completion);
            else
                RunSyncOnBackgroundThread(sender, id, channel, method, payload, completion);
            return completion.Task.GetAwaiter().GetResult();
        }
        finally
        {
            _pending.TryRemove(id, out _);
            _slots.Release();
        }
    }

    private void RunSyncOnUiThread(
        IPluginTransport sender,
        long id,
        ChannelId channel,
        string method,
        byte[] payload,
        TaskCompletionSource<object?> completion
    )
    {
        sender.SendPlugin(Packet(id, channel, 1, payload));
        if (completion.Task.IsCompleted)
            return;
        if (sender.TryPumpReplies(this))
        {
            if (completion.Task.IsCompleted)
                return;
            // In-process: the handler of a synchronous method must have replied inline.
            _pending.TryRemove(id, out _);
            SendCancel(sender, id, channel);
            completion.TrySetException(
                new NativeChannelException(
                    "sync_not_completed",
                    $"Native method '{method}' did not reply before returning. Declare it asynchronous or reply inline."
                )
            );
            return;
        }
        _remoteObserved = true;
        WaitOnUiThread(sender, id, channel, method, completion);
    }

    private void RunSyncOnBackgroundThread(
        IPluginTransport sender,
        long id,
        ChannelId channel,
        string method,
        byte[] payload,
        TaskCompletionSource<object?> completion
    )
    {
        dispatcher.Post(() =>
        {
            if (!_pending.ContainsKey(id))
                return;
            try
            {
                sender.SendPlugin(Packet(id, channel, 1, payload));
                // An in-process reply is already queued; deliver it without waiting for the next tick.
                if (!completion.Task.IsCompleted && !sender.TryPumpReplies(this))
                    _remoteObserved = true;
            }
            catch (Exception error)
            {
                if (_pending.TryRemove(id, out var call))
                    call.TrySetException(error);
            }
        });
        var timeout = SyncTimeout;
        // Task.Wait throws an AggregateException for a faulted or cancelled task; the caller
        // re-throws the original exception from the task itself.
        if (!((IAsyncResult)completion.Task).AsyncWaitHandle.WaitOne(timeout))
            Expire(sender, id, channel, method, completion, post: true);
    }

    private void WaitOnUiThread(
        IPluginTransport sender,
        long id,
        ChannelId channel,
        string method,
        TaskCompletionSource<object?> completion
    )
    {
        using var waiter = new AutoResetEvent(false);
        var previous = Interlocked.Exchange(ref _uiWaiter, waiter);
        var handles = new[] { ((IAsyncResult)completion.Task).AsyncWaitHandle, waiter };
        var timeout = SyncTimeout;
        var started = Stopwatch.GetTimestamp();
        try
        {
            while (!completion.Task.IsCompleted)
            {
                DrainSyncHostCalls();
                if (completion.Task.IsCompleted)
                    break;
                int slice = Timeout.Infinite;
                if (timeout != Timeout.InfiniteTimeSpan)
                {
                    var remaining = timeout - Stopwatch.GetElapsedTime(started);
                    if (remaining <= TimeSpan.Zero)
                    {
                        Expire(sender, id, channel, method, completion, post: false);
                        break;
                    }
                    slice = (int)Math.Min(remaining.TotalMilliseconds + 1, int.MaxValue - 1);
                }
                WaitHandle.WaitAny(handles, slice);
            }
        }
        finally
        {
            Interlocked.Exchange(ref _uiWaiter, previous);
            // Host calls queued while a nested wait was active belong to the outer waiter.
            previous?.Set();
        }
    }

    private void Expire(
        IPluginTransport sender,
        long id,
        ChannelId channel,
        string method,
        TaskCompletionSource<object?> completion,
        bool post
    )
    {
        if (!_pending.TryRemove(id, out _))
            return; // The reply won the race.
        if (post)
        {
            try
            {
                dispatcher.Post(() => SendCancel(sender, id, channel));
            }
            catch
            { /* A stopped dispatcher cannot deliver cancellation. */
            }
        }
        else
            SendCancel(sender, id, channel);
        var seconds = SyncTimeout.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
        completion.TrySetException(
            new NativeChannelException(
                "sync_timeout",
                _remoteObserved
                    ? $"Native method '{method}' did not reply within {seconds} s. The call crossed the preview connection."
                    : $"Native method '{method}' did not reply within {seconds} s."
            )
        );
    }

    private static void SendCancel(IPluginTransport sender, long id, ChannelId channel)
    {
        try
        {
            sender.SendPlugin(Packet(id, channel, 2, []));
        }
        catch
        { /* The caller is already failing. */
        }
    }
}
