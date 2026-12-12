// Source-included by each app (not part of FniSlice.Shared.dll) so it can use
// the platform display callback. One driver for every framework keeps the
// scroll speed and the frame accounting identical; an app only supplies a
// "set the list's scroll offset" callback.
#if IOS || MACOS
using CoreAnimation;
using Foundation;
#endif
#if MACOS
using AppKit;
using ObjCRuntime;
#endif

namespace FniSlice.Shared;

public static class ScrollBench
{
    /// Points scrolled per second. Constant, so a slow frame does not slow the scroll.
    public const double Velocity = 2400;
    public const double Seconds = 10;

    /// iOS: launch with SIMCTL_CHILD_FNI_BENCH=scroll. Android: create
    /// /sdcard/Android/data/<applicationId>/files/fni-bench before launch.
    public static bool Requested(string applicationId) =>
        Environment.GetEnvironmentVariable("FNI_BENCH") == "scroll"
        || File.Exists($"/sdcard/Android/data/{applicationId}/files/fni-bench");

#if IOS || MACOS
    /// Scrolls with <paramref name="setOffset"/> for <see cref="Seconds"/> and
    /// prints one FNI_SCROLL line. Must be called on the main thread after the
    /// list has content. On macOS the display link of <paramref name="view"/>'s
    /// screen paces the scroll (macOS 14+).
    public static void Run(Action<double> setOffset, double maxOffset
#if MACOS
        , NSView view
#endif
    )
    {
        var intervals = new List<double>(1500);
        double start = 0,
            last = 0,
            expected = 0;
        CADisplayLink? link = null;
        void Tick()
        {
            var now = link!.Timestamp;
            if (start == 0)
            {
                start = last = now;
                expected = link.Duration > 0 ? link.Duration : 1.0 / 60;
                return;
            }
            intervals.Add((now - last) * 1000);
            last = now;
            var elapsed = now - start;
            setOffset(Math.Min(maxOffset, elapsed * Velocity));
            if (elapsed >= Seconds)
            {
                link.Invalidate();
                Report(intervals, expected * 1000, elapsed);
            }
        }
#if IOS
        link = CADisplayLink.Create(Tick);
#else
        var target = new LinkTarget(Tick);
        link = view.GetDisplayLink(target, new Selector("tick:"));
#endif
        link.AddToRunLoop(NSRunLoop.Main, NSRunLoopMode.Common);
    }

#if MACOS
    private sealed class LinkTarget(Action tick) : NSObject
    {
        [Export("tick:")]
        public void OnTick(CADisplayLink _) => tick();
    }
#endif
#else
    public static void Run(Action<double> setOffset, double maxOffset) =>
        Console.WriteLine("FNI_SCROLL unsupported (Android is measured externally)");
#endif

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
        // Apple's hitch-time ratio: time past each frame's deadline per second.
        var hitchMs = intervals.Sum(i => Math.Max(0, i - expectedMs));
        var hitches = intervals.Count(i => i > expectedMs * 1.5);
        Console.WriteLine(
            FormattableString.Invariant(
                $"FNI_SCROLL frames={intervals.Count} expected_ms={expectedMs:F2} p50_ms={Percentile(0.5):F2} p95_ms={Percentile(0.95):F2} p99_ms={Percentile(0.99):F2} max_ms={sorted[^1]:F2} hitches={hitches} hitch_ms_per_s={hitchMs / seconds:F1}"
            )
        );
    }
}
