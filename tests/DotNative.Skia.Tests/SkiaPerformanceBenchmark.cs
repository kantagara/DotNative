using System.Diagnostics;
using DotNative;
using DotNative.Hosting;
using DotNative.Skia;
using SkiaSharp;

// Timing harness, not a pass/fail test: DOTNATIVE_SKIA_BENCH=1 dotnet run --project tests/DotNative.Skia.Tests -c Release
internal static class SkiaPerformanceBenchmark
{
    internal static void Run()
    {
        if (Environment.GetEnvironmentVariable("DOTNATIVE_SKIA_BENCH") != "1")
            return;
        using var renderer = new SkiaRenderer();
        var dispatcher = new Dispatcher();
        var feed = new Feed();
        var timed = new TimedTransport(renderer);
        using var host = new RenderHost(feed, dispatcher, timed);
        host.SetViewport(390, 844);
        var watch = Stopwatch.StartNew();
        host.RenderNow();
        Console.WriteLine(
            $"BENCH initial render ({Feed.Rows} rows): {watch.Elapsed.TotalMilliseconds:F1} ms"
        );
        using var surface = SKSurface.Create(new SKImageInfo(390, 844));

        Time(
            "one-row state change (reconcile+flush)",
            60,
            i =>
            {
                feed.Selected.Value = i % Feed.Rows;
                dispatcher.Drain();
            },
            timed.Reset
        );
        Console.WriteLine(
            $"BENCH   of which SkiaRenderer.Flush: {timed.Elapsed.TotalMilliseconds / timed.Count:F3} ms/flush"
        );
        Time(
            "draw unchanged frame",
            120,
            _ =>
            {
                surface.Canvas.Clear(SKColors.White);
                renderer.Draw(surface.Canvas);
                surface.Flush();
            }
        );
        Time(
            "state change + draw",
            60,
            i =>
            {
                feed.Selected.Value = (i + 7) % Feed.Rows;
                dispatcher.Drain();
                surface.Canvas.Clear(SKColors.White);
                renderer.Draw(surface.Canvas);
                surface.Flush();
            }
        );
    }

    private static void Time(
        string label,
        int iterations,
        Action<int> body,
        Action? afterWarmup = null
    )
    {
        for (int i = 0; i < 3; i++)
            body(i);
        afterWarmup?.Invoke();
        long allocated = GC.GetTotalAllocatedBytes(precise: true);
        int gen0 = GC.CollectionCount(0),
            gen2 = GC.CollectionCount(2);
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < iterations; i++)
            body(i + 3);
        watch.Stop();
        Console.WriteLine(
            $"BENCH {label}: {watch.Elapsed.TotalMilliseconds / iterations:F3} ms/iteration, "
                + $"{(GC.GetTotalAllocatedBytes(precise: true) - allocated) / iterations / 1024} KiB allocated, "
                + $"GCs gen0 {GC.CollectionCount(0) - gen0} gen2 {GC.CollectionCount(2) - gen2}"
        );
    }

    private sealed class TimedTransport(SkiaRenderer renderer) : ICommandTransport
    {
        private readonly Stopwatch _watch = new();
        internal int Count { get; private set; }
        internal TimeSpan Elapsed => _watch.Elapsed;

        internal void Reset()
        {
            _watch.Reset();
            Count = 0;
        }

        public void Flush(ReadOnlySpan<byte> commands)
        {
            _watch.Start();
            renderer.Flush(commands);
            _watch.Stop();
            Count++;
        }
    }

    private sealed class Feed : Component
    {
        internal const int Rows = 300;
        public State<int> Selected { get; } = new(0);

        public override Element Build() =>
            new ScrollView(
                new VStack(
                    Enumerable
                        .Range(0, Rows)
                        .Select(i =>
                            (Element)
                                new VStack(
                                    new Text(
                                        i == Selected.Value
                                            ? $"Row {i} is selected and its wrapped description changes"
                                            : $"Row {i}: the quick brown fox jumps over the lazy dog, twice over"
                                    ).FontSize(15),
                                    new Button($"Action {i}", () => { }).Height(36)
                                )
                                    .Padding(8)
                                    .BackgroundColor(
                                        i == Selected.Value ? Color.White : new Color(245, 245, 245)
                                    )
                                    .CornerRadius(6)
                        )
                        .ToArray()
                )
            );
    }

    private sealed class Dispatcher : IUiDispatcher
    {
        private readonly Queue<Action> _queue = new();

        public bool CheckAccess() => true;

        public void Post(Action action) => _queue.Enqueue(action);

        public void Drain()
        {
            while (_queue.TryDequeue(out var action))
                action();
        }
    }
}
