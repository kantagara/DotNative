using System.Diagnostics;
using DotNative.ContractSample;
using DotNative.Plugins;

/// <summary>
/// One session: pumping UI dispatcher (the test thread), fake native side, <c>PlatformChannels</c>
/// and the generated <c>SampleApiClient</c>. Every wait is bounded; nothing here can hang a test.
/// </summary>
internal sealed class Rig : IDisposable
{
    internal static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    public Rig(TransportMode mode, Action<FakeNative>? configure = null)
    {
        Mode = mode;
        Ui = new PumpingDispatcher();
        Native = new FakeNative(mode, Ui);
        configure?.Invoke(Native);
        Channels = new PlatformChannels(Ui, Native) { SyncTimeout = TimeSpan.FromSeconds(6) };
        Api = new SampleApiClient(Channels);
    }

    public TransportMode Mode { get; }

    public PumpingDispatcher Ui { get; }

    public FakeNative Native { get; }

    public PlatformChannels Channels { get; }

    public ISampleApi Api { get; }

    /// <summary>Runs one UI-thread tick: dispatcher work, queued native replies, queued host requests.</summary>
    public int Pump()
    {
        var work = Ui.Pump();
        Native.TryPumpReplies(Channels);
        Native.PumpHostRequests(Channels);
        return work;
    }

    public void PumpUntil(Func<bool> condition, string what)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!condition())
        {
            if (Pump() == 0)
                Thread.Sleep(1);
            if (stopwatch.Elapsed > Limit)
                throw new TimeoutException("Timed out waiting for " + what);
        }
    }

    /// <summary>Pumps for a fixed time (used to prove that something does not happen).</summary>
    public void PumpFor(TimeSpan duration)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < duration)
        {
            if (Pump() == 0)
                Thread.Sleep(1);
        }
    }

    public void Await(Task task)
    {
        PumpUntil(() => task.IsCompleted, "a task");
        task.GetAwaiter().GetResult();
    }

    public T Await<T>(Task<T> task)
    {
        Await((Task)task);
        return task.GetAwaiter().GetResult();
    }

    public T Await<T>(ValueTask<T> task) => Await(task.AsTask());

    public void Await(ValueTask task) => Await(task.AsTask());

    /// <summary>Runs <paramref name="body"/> on a pool thread while the test thread keeps pumping.</summary>
    public T Background<T>(Func<T> body) => Await(Task.Run(body));

    public void Background(Action body) => Await(Task.Run(body));

    /// <summary>
    /// Native performs a sync host call. In-process native code is on the UI thread; a remote
    /// native thread is another thread, so the test thread keeps pumping while it blocks.
    /// </summary>
    public HostResult HostSync(
        DotNative.Plugins.NativeContract contract,
        string method,
        Dictionary<string, object?> arguments,
        string? hash = null
    ) =>
        Mode == TransportMode.InProcess
            ? Native.CallHostSync(contract, method, arguments, hash)
            : Await(Task.Run(() => Native.CallHostSync(contract, method, arguments, hash)));

    public TException Throws<TException>(Func<Task> body, bool exact = false)
        where TException : Exception
    {
        Task task;
        try
        {
            task = body();
        }
        catch (TException error)
        {
            return error;
        }
        PumpUntil(() => task.IsCompleted, "a failing task");
        try
        {
            task.GetAwaiter().GetResult();
        }
        catch (TException error)
        {
            if (exact && error.GetType() != typeof(TException))
                throw new Exception(
                    $"Expected exactly {typeof(TException).Name} but got {error.GetType().Name}: {error.Message}"
                );
            return error;
        }
        catch (Exception other)
        {
            throw new Exception(
                $"Expected {typeof(TException).Name} but got {other.GetType().Name}: {other.Message}"
            );
        }
        throw new Exception($"Expected {typeof(TException).Name} but the task succeeded.");
    }

    public async Task<List<T>> Drain<T>(IAsyncEnumerable<T> source)
    {
        var items = new List<T>();
        await foreach (var item in source)
            items.Add(item);
        return items;
    }

    public void Dispose()
    {
        Channels.Dispose();
        Native.Dispose();
        if (Native.Faults.TryPeek(out var fault))
            throw new Exception("The fake native side faulted: " + fault);
    }
}
