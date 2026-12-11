namespace FniSlice.Avalonia.Services;

/// <summary>What the heads tell the shared UI before the Avalonia application starts.</summary>
public static class AppServices
{
    /// <summary>The real app draws a different back chevron on iOS.</summary>
    public static bool IsIos { get; set; }

    /// <summary>Set by a head from ScrollBench.Requested: skips the language card and login, opens Home.</summary>
    public static bool ScrollBenchRequested { get; set; }

    /// <summary>Set by a head to ScrollBench.Run (linked from Shared/Bench).</summary>
    public static Action<Action<double>, double>? RunScrollBench { get; set; }
}
