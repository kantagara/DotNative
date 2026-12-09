using DotNative;
using DotNative.Skia;
using SkiaSharp;

internal static class BidiTests
{
    internal static void Run()
    {
        const string hebrew = "שלום world 123";
        var ltr = SkiaBidi.Runs(hebrew, 1);
        Check(
            ltr.Length == 2
                && Text(hebrew, ltr[0]) == "שלום"
                && ltr[0].RightToLeft
                && Text(hebrew, ltr[1]) == " world 123"
                && !ltr[1].RightToLeft,
            "LTR paragraph keeps Latin and digits after Hebrew"
        );
        var rtl = SkiaBidi.Runs(hebrew, 2);
        Check(
            Text(hebrew, rtl[0]) == "world 123"
                && Text(hebrew, rtl[^1]) == "שלום "
                && rtl[^1].RightToLeft,
            "RTL paragraph places Latin and digits visually left of Hebrew"
        );
        Check(
            SkiaBidi.Runs(hebrew, 0).SequenceEqual(rtl),
            "auto base uses the first strong character"
        );
        const string arabic = "مرحبا ABC ١٢٣ 456";
        var visual = SkiaBidi
            .Runs(arabic, 2)
            .Select(r => Text(arabic, r).Trim())
            .Where(t => t.Length > 0)
            .ToArray();
        Check(
            visual.SequenceEqual(["456", "١٢٣", "ABC", "مرحبا"]),
            "Arabic with Latin, Arabic-Indic and European digits: " + string.Join("|", visual)
        );
        Check(
            !SkiaBidi.ContainsRightToLeft("Hello 123 🙂") && SkiaBidi.ContainsRightToLeft("aא"),
            "LTR fast path detection"
        );
        Check(
            SkiaBidi.Runs("🙂 שלום", 1).Sum(r => r.Length) == "🙂 שלום".Length,
            "UTF-16 offsets cover surrogate pairs"
        );

        using var start = Render(
            new Text("ABC 123").FontSize(20).TextAlignment(TextAlignment.Start),
            FlowDirection.RightToLeft
        );
        var (left, right) = Ink(start);
        Check(
            right >= 185 && left > 100,
            $"RTL start alignment hugs the right edge ({left}-{right})"
        );
        using var startLtr = Render(
            new Text("ABC 123").FontSize(20).TextAlignment(TextAlignment.Start),
            FlowDirection.LeftToRight
        );
        Check(Ink(startLtr).Left < 10, "LTR start alignment stays on the left edge");
        using var mixed = Render(
            new Text(arabic).FontSize(20).TextAlignment(TextAlignment.End),
            FlowDirection.RightToLeft
        );
        var (mixedLeft, mixedRight) = Ink(mixed);
        Check(
            mixedLeft < 20 && mixedRight > mixedLeft,
            $"RTL end alignment hugs the left edge ({mixedLeft}-{mixedRight})"
        );
        using var row = Render(
            new HStack(new Text("A").FontSize(20), new Text("B").FontSize(20)),
            FlowDirection.RightToLeft
        );
        Check(Ink(row).Right >= 180, "RTL rows start at the right");
        Console.WriteLine(
            "PASS BiDi runs for mixed Hebrew/Arabic/Latin/digits, RTL start/end alignment and RTL rows"
        );
    }

    private static string Text(string text, SkiaBidi.Run run) =>
        text.Substring(run.Start, run.Length);

    private static (int Left, int Right) Ink(SKBitmap bitmap)
    {
        int left = int.MaxValue,
            right = -1;
        for (int x = 0; x < bitmap.Width; x++)
        for (int y = 0; y < bitmap.Height; y++)
            if (bitmap.GetPixel(x, y).Red < 128)
            {
                left = Math.Min(left, x);
                right = Math.Max(right, x);
            }
        return (left, right);
    }

    private static SKBitmap Render(Element element, FlowDirection direction)
    {
        var dispatcher = new Dispatcher();
        using var renderer = new SkiaRenderer();
        using var host = new RenderHost(
            new Root(new VStack(element).Width(200).FlowDirection(direction)),
            dispatcher,
            renderer
        );
        host.SetViewport(200, 40);
        host.RenderNow();
        var bitmap = new SKBitmap(200, 40);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        renderer.Draw(canvas);
        return bitmap;
    }

    private static void Check(bool value, string message)
    {
        if (!value)
            throw new Exception(message);
    }

    private sealed class Root(Element element) : Component
    {
        public override Element Build() => element;
    }
}
