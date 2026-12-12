using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using FniSlice.Shared;

namespace FniSlice.Avalonia.Desktop;

/// <summary>macOS counterpart of ScrollBench.Run (iOS uses CADisplayLink): same velocity, duration and FNI_SCROLL line, driven by the window's animation frames.</summary>
public static class DesktopScrollBench
{
    public static void Run(Action<double> setOffset, double maxOffset)
    {
        if (
            Application.Current?.ApplicationLifetime
            is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } window }
        )
            return;
        var intervals = new List<double>(1500);
        TimeSpan? start = null,
            last = null;
        void Frame(TimeSpan now)
        {
            if (start is null)
                start = last = now;
            else
            {
                intervals.Add((now - last!.Value).TotalMilliseconds);
                last = now;
                var elapsed = (now - start.Value).TotalSeconds;
                setOffset(Math.Min(maxOffset, elapsed * ScrollBench.Velocity));
                if (elapsed >= ScrollBench.Seconds)
                {
                    Report(intervals, 1000.0 / 60, elapsed);
                    return;
                }
            }
            window.RequestAnimationFrame(Frame);
        }
        window.RequestAnimationFrame(Frame);
    }

    private static void Report(List<double> intervals, double expectedMs, double seconds)
    {
        if (intervals.Count == 0)
        {
            Console.WriteLine("FNI_SCROLL frames=0");
            return;
        }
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
