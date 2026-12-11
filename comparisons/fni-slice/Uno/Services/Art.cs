using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using SkiaSharp;
using Windows.UI;

namespace FniSlice.Uno.Services;

/// <summary>
/// The Shared PNG icons the real screens recolour: drawn in one colour with their alpha kept,
/// using the SkiaSharp that Uno itself renders with. Results are cached.
/// </summary>
public static class Art
{
    private static readonly Dictionary<(string, Color), ImageSource> Cache = [];

    public static ImageSource Tint(string asset, Color color)
    {
        if (Cache.TryGetValue((asset, color), out var cached))
            return cached;
        using var source = SKBitmap.Decode(Native.ReadAsset(asset));
        using var surface = SKSurface.Create(new SKImageInfo(source.Width, source.Height));
        using var paint = TintPaint(color);
        surface.Canvas.DrawBitmap(source, 0, 0, paint);
        return Cache[(asset, color)] = Encode(surface);
    }

    private static SKPaint TintPaint(Color color) =>
        new()
        {
            ColorFilter = SKColorFilter.CreateBlendMode(
                new SKColor(color.R, color.G, color.B, color.A),
                SKBlendMode.SrcIn
            ),
        };

    private static ImageSource Encode(SKSurface surface)
    {
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        var bitmap = new BitmapImage();
        bitmap.SetSource(new MemoryStream(data.ToArray()).AsRandomAccessStream());
        return bitmap;
    }
}
