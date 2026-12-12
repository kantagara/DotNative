using System.Diagnostics;
using Microsoft.UI.Xaml.Media;

namespace FniSlice.Shared;

/// <summary>
/// The desktop head's scroll driver: same constants and same FNI_SCROLL line as Shared ScrollBench
/// (which only has an iOS frame clock), driven by the renderer's per-frame callback.
/// </summary>
public static class ScrollBench
{
    public const double Velocity = 2400;
    public const double Seconds = 10;

    public static bool Requested(string applicationId) =>
        Environment.GetEnvironmentVariable("FNI_BENCH") == "scroll";

    public static void Run(Action<double> setOffset, double maxOffset)
    {
        var intervals = new List<double>(1500);
        var clock = Stopwatch.StartNew();
        double start = -1,
            last = 0;
        EventHandler<object>? handler = null;
        handler = (_, _) =>
        {
            var now = clock.Elapsed.TotalSeconds;
            if (start < 0)
            {
                start = last = now;
                return;
            }
            intervals.Add((now - last) * 1000);
            last = now;
            var elapsed = now - start;
            setOffset(Math.Min(maxOffset, elapsed * Velocity));
            if (elapsed >= Seconds)
            {
                CompositionTarget.Rendering -= handler;
                // Uno has no display-link duration: a median under 12 ms means a 120 Hz display.
                var median = intervals.OrderBy(i => i).ElementAt(intervals.Count / 2);
                Report(intervals, median < 12 ? 1000.0 / 120 : 1000.0 / 60, elapsed);
            }
        };
        CompositionTarget.Rendering += handler;
    }

    private static void Report(List<double> intervals, double expectedMs, double seconds)
    {
        var sorted = intervals.OrderBy(i => i).ToArray();
        double Percentile(double p) =>
            sorted[Math.Min(sorted.Length - 1, (int)Math.Ceiling(p * sorted.Length) - 1)];
        var hitchMs = intervals.Sum(i => Math.Max(0, i - expectedMs));
        var hitches = intervals.Count(i => i > expectedMs * 1.5);
        Console.WriteLine(
            FormattableString.Invariant(
                $"FNI_SCROLL frames={intervals.Count} expected_ms={expectedMs:F2} p50_ms={Percentile(0.5):F2} p95_ms={Percentile(0.95):F2} p99_ms={Percentile(0.99):F2} max_ms={sorted[^1]:F2} hitches={hitches} hitch_ms_per_s={hitchMs / seconds:F1}"
            )
        );
    }
}
