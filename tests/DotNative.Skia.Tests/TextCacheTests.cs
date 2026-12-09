using System.Text.RegularExpressions;
using DotNative;
using DotNative.Hosting;
using DotNative.Skia;
using SkiaSharp;
using SkiaSharp.HarfBuzz;

internal static class TextCacheTests
{
    internal static void Run()
    {
        // Cached glyph runs paint exactly what DrawShapedText paints.
        using var cache = new SkiaTextCache();
        using var typeface = SKTypeface.FromFamilyName("Arial") ?? SKTypeface.Default;
        var node = Node(typeface, 17);
        var font = cache.Font(node);
        Check(ReferenceEquals(font, cache.Font(node)), "fonts are cached per typeface and size");
        foreach (var text in new[] { "Héllo, wörld fi ffl", "é 🙂 👩‍👩‍👧 ok", "" })
        {
            using var expected = Paint(c =>
                c.DrawShapedText(font.Shaper, text, 10.25f, 40.5f, SKTextAlign.Left, font.Font, Ink)
            );
            using var actual = Paint(c =>
                SkiaTextCache.Draw(c, cache.Shape(font, text), 10.25f, 40.5f, Ink)
            );
            Check(expected.Bytes.SequenceEqual(actual.Bytes), $"cached glyph run matches: {text}");
            Check(
                Math.Abs(cache.Shape(font, text).Width - font.Width(text)) < 1e-4,
                "cached width matches shaping"
            );
        }

        // Manual tokenizers match the regular expressions they replaced.
        foreach (
            var text in new[]
            {
                "",
                " ",
                "a",
                "two  words\there ",
                " \n\nmixed nbsp em\r\nline\n",
                "🙂 emoji\n tail",
            }
        )
        {
            Check(
                SkiaTextRenderer
                    .Tokens(text)
                    .SequenceEqual(Regex.Matches(text, @"\s+|\S+").Select(m => m.Value)),
                $"plain tokens: {Regex.Escape(text)}"
            );
            Check(
                SkiaRichText
                    .Tokens(text)
                    .SequenceEqual(Regex.Matches(text, @"\n|[^\S\n]+|[^\s]+").Select(m => m.Value)),
                $"rich tokens: {Regex.Escape(text)}"
            );
        }

        // Resources held by reused scene nodes are touched, not evicted.
        using var resources = new SkiaResources(budget: 2 * 1024, maxEntries: 64);
        var kept = Png(1);
        resources.BeginGeneration();
        var image = resources.Image(kept)!;
        for (int generation = 0; generation < 6; generation++)
        {
            resources.BeginGeneration();
            resources.Touch(image);
            resources.Image(Png(10 + generation));
        }
        Check(ReferenceEquals(resources.Image(kept), image), "touched image survives eviction");

        // Viewport culling and record reuse keep painting identical across flushes.
        using var renderer = new SkiaRenderer();
        var list = new LongList();
        var dispatcher = new Dispatcher();
        using var host = new RenderHost(list, dispatcher, renderer);
        host.SetViewport(200, 300);
        host.RenderNow();
        using var first = Paint(renderer.Draw, 200, 300);
        list.Marker.Value = 1;
        dispatcher.Drain();
        list.Marker.Value = 0;
        dispatcher.Drain();
        using var second = Paint(renderer.Draw, 200, 300);
        Check(first.Bytes.SequenceEqual(second.Bytes), "reused records paint identically");
        Check(
            Enumerable.Range(0, 40).Any(i => renderer.HitTest(100, i * 5) != 0),
            "visible button remains hit-testable"
        );
        Console.WriteLine(
            "PASS cached glyph runs, tokenizers, resource touch and culled redraw consistency"
        );
    }

    private static readonly SKPaint Ink = new() { IsAntialias = true, Color = SKColors.Black };

    private sealed class Pixels(SKBitmap bitmap) : IDisposable
    {
        internal byte[] Bytes { get; } = bitmap.Bytes;

        public void Dispose() => bitmap.Dispose();
    }

    private static Pixels Paint(Action<SKCanvas> draw, int width = 240, int height = 64)
    {
        var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        draw(canvas);
        canvas.Flush();
        return new Pixels(bitmap);
    }

    private static SkiaNode Node(SKTypeface typeface, float size) =>
        new(
            1,
            0,
            2,
            true,
            SKRect.Create(0, 0, 200, 40),
            size,
            0,
            1,
            false,
            SKColors.Transparent,
            SKColors.Black,
            0,
            0,
            "",
            0,
            new SkiaTextStyle(typeface, 0, 0, 0, 0, 400, false),
            null,
            0,
            null,
            0,
            SKColors.Transparent,
            0,
            0,
            1,
            1,
            0,
            "",
            SKColors.Gray,
            false,
            0,
            0,
            0,
            0,
            0,
            false,
            new SkiaBox(
                [0, 0, 0, 0],
                [0, 0, 0, 0],
                [default, default, default, default],
                [0, 0, 0, 0]
            ),
            new SkiaBackground(null, null, 0, SKColors.Transparent, 0, 0, 0),
            [],
            0,
            SKMatrix.Identity,
            false,
            TextInputOptions.Default
        );

    private static byte[] Png(int seed)
    {
        using var bitmap = new SKBitmap(16, 16);
        bitmap.Erase(new SKColor((byte)(seed * 20), 80, 160));
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static void Check(bool value, string message)
    {
        if (!value)
            throw new Exception(message);
    }

    private sealed class LongList : Component
    {
        public State<int> Marker { get; } = new(0);

        public override Element Build() =>
            new ScrollView(
                new VStack(
                    Enumerable
                        .Range(0, 60)
                        .Select(i =>
                            (Element)
                                new VStack(
                                    new Text($"Row {i} {Marker.Value} with wrapping text content"),
                                    new Button($"Go {i}", () => { }).Height(32)
                                )
                                    .Padding(6)
                                    .BackgroundColor(new Color(240, 240, 250))
                                    .Shadow(Color.Black, 2, 2, 4)
                        )
                        .ToArray()
                )
            );
    }
}
