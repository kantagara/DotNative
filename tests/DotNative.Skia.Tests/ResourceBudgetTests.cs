using DotNative.Skia;
using SkiaSharp;

internal static class ResourceBudgetTests
{
    internal static void Run()
    {
        if (Environment.GetEnvironmentVariable("DOTNATIVE_SKIA_MEMORY") == "1")
            Gallery();
        // 16x16 RGBA = 1 KiB decoded; a 3 KiB budget holds three images.
        using var resources = new SkiaResources(budget: 3 * 1024, maxEntries: 64);
        var images = Enumerable.Range(0, 8).Select(i => Png(i)).ToArray();
        for (var frame = 0; frame < images.Length; frame++)
        {
            resources.BeginGeneration();
            Check(resources.Image(images[frame]) is not null, $"frame {frame} image decodes");
        }
        Check(resources.Bytes <= 3 * 1024, "stale images are evicted to stay within budget");

        using (var cache = new SkiaResources(budget: 8192))
        {
            cache.BeginGeneration();
            var reused = cache.Image(images[0])!;
            foreach (var data in images[1..4])
                cache.Image(data);
            cache.CommitGeneration();
            Check(cache.Count == 4, "live scene survives commit");
            cache.BeginGeneration();
            cache.Touch(reused);
            cache.Touch(reused);
            Check(cache.Count == 4, "previous scene survives until commit");
            cache.CommitGeneration();
            Check(cache.Count == 2 && reused.Width == 16, "one warm image plus the reused image");
            cache.BeginGeneration();
            cache.CommitGeneration();
            Check(cache.Bytes == 1024, "navigation to text-only scene trims decoded images");
            Check(
                ReferenceEquals(cache.Image(images[0]), reused),
                "most recent image remains warm"
            );
        }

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

    private static void Gallery()
    {
        using var resources = new SkiaResources();
        for (int cycle = 0; cycle < 6; cycle++)
        {
            resources.BeginGeneration();
            for (int i = 0; i < 8; i++)
                resources.Image(Png(cycle * 8 + i, 1024));
            resources.CommitGeneration();
            long gallery = resources.Bytes;
            resources.BeginGeneration();
            resources.CommitGeneration();
            Check(resources.Bytes <= 16 * 1024 * 1024, "gallery releases stale pixels on exit");
            Console.WriteLine($"GALLERY {cycle + 1} open={gallery} closed={resources.Bytes}");
        }
    }

    private static byte[] Png(int seed, int side = 16)
    {
        using var bitmap = new SKBitmap(side, side);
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
