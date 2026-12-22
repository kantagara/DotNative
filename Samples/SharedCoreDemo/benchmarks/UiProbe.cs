using System.Diagnostics;
using DotNative;

namespace SharedCoreDemo;

// Opt-in only. Post the next batch after the previous batch has returned.
// The queue delay includes intervening UI work, not compositor presentation.
internal sealed class UiProbe : IDisposable
{
    private readonly Timer timer;
    private readonly IUiDispatcher dispatcher;
    private readonly Core core;
    private readonly List<double> delays = [];
    private bool stopped;

    internal UiProbe(IUiDispatcher dispatcher, Core core)
    {
        this.dispatcher = dispatcher;
        this.core = core;
        timer = new Timer(Post, null, 3000, Timeout.Infinite);
    }

    private void Post(object? unused)
    {
        long start = Stopwatch.GetTimestamp();
        try
        {
            dispatcher.Post(() => Measure(start));
        }
        catch (Exception e)
        {
            Debug.WriteLine(e);
        }
    }

    private void Measure(long start)
    {
        if (stopped)
            return;
        delays.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        if (delays.Count <= 100)
        {
            core.Burst(100);
            timer.Change(16, Timeout.Infinite);
            return;
        }
        var values = delays.Skip(1).Order().ToArray();
        File.WriteAllText(
            Path.Combine(AppContext.BaseDirectory, "queue.log"),
            FormattableString.Invariant(
                $"Queue ms median={(values[49] + values[50]) / 2:F3} p95={values[94]:F3} max={values[99]:F3}"
            )
        );
    }

    public void Dispose()
    {
        stopped = true;
        timer.Dispose();
    }
}
