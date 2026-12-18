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
