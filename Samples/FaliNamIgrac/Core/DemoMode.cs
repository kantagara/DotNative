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
        DemoMode.IsEnabled && FniSlice.Shared.ScrollBench.Requested("com.dotnative.falinamigrac");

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
        FniSlice.Shared.ScrollBench.Run(offset => scroll.JumpTo((float)offset), 1e9);
    }
}
