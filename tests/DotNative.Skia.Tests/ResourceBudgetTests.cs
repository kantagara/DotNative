using DotNative.Skia;
using SkiaSharp;

internal static class ResourceBudgetTests
{
    internal static void Run()
    {
        // 16x16 RGBA = 1 KiB decoded; a 3 KiB budget holds three images.
        using var resources = new SkiaResources(budget: 3 * 1024, maxEntries: 64);
        var images = Enumerable.Range(0, 8).Select(Png).ToArray();
        for (var frame = 0; frame < images.Length; frame++)
        {
            resources.BeginGeneration();
            Check(resources.Image(images[frame]) is not null, $"frame {frame} image decodes");
        }
        Check(resources.Bytes <= 3 * 1024, "stale images are evicted to stay within budget");

        // Images used by the current and previous scenes are never released mid-flush.
        resources.BeginGeneration();
        var live = resources.Image(images[^1])!;
        var previous = resources.Image(images[^2])!;
        resources.BeginGeneration();
        resources.Image(images[0]);
        resources.Image(images[1]);
        Check(live.Width == 16 && previous.Width == 16, "live images survive eviction");

        // A visible scene larger than the budget overruns softly instead of faulting.
        resources.BeginGeneration();
        foreach (var image in images[..5])
            resources.Image(image);
        Check(resources.Bytes > 3 * 1024, "visible scene may exceed the soft budget");
        resources.BeginGeneration();
        resources.BeginGeneration();
        resources.Image(images[7]);
        Check(resources.Bytes <= 3 * 1024, "overrun is reclaimed once scenes move on");
    }

    private static byte[] Png(int seed)
    {
        using var bitmap = new SKBitmap(16, 16);
        bitmap.Erase(new SKColor((byte)(seed * 30), 80, 160));
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static void Check(bool value, string message)
    {
        if (!value)
            throw new Exception(message);
    }
}
