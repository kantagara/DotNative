using FniSlice.Shared;

namespace FniSlice.Avalonia.Services;

/// <summary>
/// Platform capabilities that Avalonia does not provide. Implemented in the iOS and Android heads.
/// Photo picking uses Avalonia's own IStorageProvider, so it is not here.
/// </summary>
public interface IPlatformServices
{
    IKeyValueStore Preferences { get; }
    ISecureStore SecureStore { get; }

    /// <summary>Opens the platform maps app at the coordinates. Returns false if no app handled it.</summary>
    Task<bool> OpenMapsAsync(double latitude, double longitude, string label);

    /// <summary>Shows the system share sheet with plain text.</summary>
    Task ShareTextAsync(string text);
}

public static class AppServices
{
    /// <summary>Set by the head before the Avalonia application starts.</summary>
    public static IPlatformServices? Platform { get; set; }

    /// <summary>Set by the Android head so the hardware back button can navigate inside the app.</summary>
    public static Func<bool>? HandleBack { get; set; }

    /// <summary>Set by a head from ScrollBench.Requested: skips the language card and login, opens Home.</summary>
    public static bool ScrollBenchRequested { get; set; }

    /// <summary>Set by a head to ScrollBench.Run (linked from Shared/Bench).</summary>
    public static Action<Action<double>, double>? RunScrollBench { get; set; }
}
