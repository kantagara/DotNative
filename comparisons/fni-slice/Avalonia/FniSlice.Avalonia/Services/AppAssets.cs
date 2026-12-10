using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace FniSlice.Avalonia.Services;

/// <summary>Bitmaps linked from Shared/Assets, decoded once. Paths are relative to Assets, e.g. "sports/football.png".</summary>
public static class AppAssets
{
    private static readonly Dictionary<string, Bitmap> Cache = new();

    public static Bitmap? Load(string path)
    {
        if (Cache.TryGetValue(path, out var cached))
            return cached;
        var uri = new Uri($"avares://FniSlice.Avalonia/Assets/{path}");
        if (!AssetLoader.Exists(uri))
            return null;
        using var stream = AssetLoader.Open(uri);
        var bitmap = new Bitmap(stream);
        Cache[path] = bitmap;
        return bitmap;
    }
}
