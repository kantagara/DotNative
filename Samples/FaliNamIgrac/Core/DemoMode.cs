using DotNative;

namespace FaliNamIgrac;

// Offline demo mode: no backend, no .env and no Firebase. Enabled by FNI_DEMO=1, or
// implicitly when FNI_API_URL is missing or empty. Evaluated once, after DotNetEnv has loaded.
public static class DemoMode
{
    public static bool IsEnabled { get; } = Evaluate();

    // Placeholder origin for the keyed "features" HttpClient. Demo screens never send to it.
    public static Uri Origin { get; } = new("https://demo.invalid/");

    private static bool Evaluate() =>
        Environment.GetEnvironmentVariable("FNI_DEMO") == "1"
        || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FNI_API_URL"));
}

// Comparison scroll benchmark (comparisons/fni-slice/Shared/Bench/ScrollBench.cs). Only in demo
// mode: starts signed in and shows all demo games in one list instead of 30-game pages.
public static class DemoBench
{
    public static bool IsEnabled { get; } =
        DemoMode.IsEnabled && FniSlice.Shared.ScrollBench.Requested(ApplicationId);

    // comparisons/fni-slice/DotNativeSlice compiles these sources under its own application id.
#if FNI_SLICE
    private const string ApplicationId = "com.fnislice.dotnative";
#else
    private const string ApplicationId = "com.dotnative.falinamigrac";
#endif

    internal static IReadOnlyList<Game>? Games { get; set; }

    private static bool started;

    // Startup measurement for the comparison: logs FNI_FIRST_FRAME once, demo mode only.
    internal static void MarkFirstFrame()
    {
        if (DemoMode.IsEnabled)
            FniSlice.Shared.StartupProbe.MarkFirstFrame();
    }

    internal static IReadOnlyList<Game> Expand(IReadOnlyList<Game> page, ScrollController scroll)
    {
        if (!IsEnabled || Games is null || page.Count == 0)
            return page;
        if (!started)
        {
            started = true;
            _ = StartAsync(scroll);
        }
        return Games;
    }

    private static async Task StartAsync(ScrollController scroll)
    {
        await Task.Delay(1500); // let the first page of cards lay out and images decode
#if IOS
        // Drive the native UIScrollView like a finger does (the other frameworks' benches set
        // the native offset too), so managed code only sees the scroll events a user causes.
        if (FindList(UIKit.UIApplication.SharedApplication.KeyWindow) is { } list)
        {
            FniSlice.Shared.ScrollBench.Run(
                offset => list.SetContentOffset(new CoreGraphics.CGPoint(0, offset), false),
                Math.Max(0, list.ContentSize.Height - list.Bounds.Height)
            );
            return;
        }
#endif
        FniSlice.Shared.ScrollBench.Run(offset => scroll.JumpTo((float)offset), 1e9);
    }

#if IOS
    // The games list is the visible scroll view with the tallest content.
    private static UIKit.UIScrollView? FindList(UIKit.UIView? root)
    {
        if (root is null || root.Hidden)
            return null;
        UIKit.UIScrollView? best = root as UIKit.UIScrollView;
        foreach (var child in root.Subviews)
            if (
                FindList(child) is { } found
                && (best is null || found.ContentSize.Height > best.ContentSize.Height)
            )
                best = found;
        return best;
    }
#endif
}
