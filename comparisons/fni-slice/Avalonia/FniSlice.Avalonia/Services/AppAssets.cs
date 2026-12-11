using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace FniSlice.Avalonia.Services;

/// <summary>Images linked from Shared/Assets, decoded once. Paths are relative to Assets, e.g. "sports/football.png".</summary>
public static class AppAssets
{
    private static readonly Dictionary<string, Bitmap> Bitmaps = new();
    private static readonly Dictionary<(string, Color), IImage> Tints = new();

    public static Bitmap Load(string path)
    {
        if (Bitmaps.TryGetValue(path, out var cached))
            return cached;
        using var stream = AssetLoader.Open(new Uri($"avares://FniSlice.Avalonia/Assets/{path}"));
        return Bitmaps[path] = new Bitmap(stream);
    }

    /// <summary>The picture's alpha filled with one colour (the real app's TintColor), made once per colour.</summary>
    public static IImage Tinted(string path, Color color)
    {
        if (Tints.TryGetValue((path, color), out var cached))
            return cached;
        var bitmap = Load(path);
        var target = new RenderTargetBitmap(bitmap.PixelSize);
        var area = new Rect(0, 0, bitmap.PixelSize.Width, bitmap.PixelSize.Height);
        using (var context = target.CreateDrawingContext())
        using (context.PushOpacityMask(new ImageBrush(bitmap) { Stretch = Stretch.Fill }, area))
            context.FillRectangle(new SolidColorBrush(color), area);
        return Tints[(path, color)] = target;
    }
}
