using System.Globalization;
using Windows.System;

namespace FniSlice.Uno.Services;

public static class MapsLauncher
{
    /// <summary>Opens the platform maps app at the game's coordinates (Apple Maps URL on iOS, geo: URI on Android).</summary>
    public static Task<bool> OpenAsync(double latitude, double longitude, string label)
    {
        var lat = latitude.ToString(CultureInfo.InvariantCulture);
        var lon = longitude.ToString(CultureInfo.InvariantCulture);
        var encoded = Uri.EscapeDataString(label);
        var uri = OperatingSystem.IsIOS()
            ? new Uri($"http://maps.apple.com/?ll={lat},{lon}&q={encoded}")
            : new Uri($"geo:{lat},{lon}?q={lat},{lon}({encoded})");
        return Launcher.LaunchUriAsync(uri).AsTask();
    }
}

public static class BrowserLauncher
{
    public static Task<bool> OpenAsync(string url) => Launcher.LaunchUriAsync(new Uri(url)).AsTask();
}
