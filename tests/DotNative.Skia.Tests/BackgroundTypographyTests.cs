using DotNative;
using DotNative.Skia;
using SkiaSharp;

internal static class BackgroundTypographyTests
{
    internal static void Run()
    {
        using var gradient = Render(
            new VStack()
                .Width(100)
                .Height(100)
                .BackgroundGradient(
                    Gradient.Linear(
                        new(0, 0),
                        new(1, 0),
                        new(0, new(255, 0, 0)),
                        new(1, new(0, 0, 255))
                    )
                )
        );
        Check(
            gradient.GetPixel(5, 50).Red > 230 && gradient.GetPixel(95, 50).Blue > 230,
            "linear gradient endpoints"
        );
        using var radial = Render(
            new VStack()
                .Width(100)
                .Height(100)
                .BackgroundGradient(
                    Gradient.Radial(new(.5f, .5f), .5f, new(0, Color.White), new(1, Color.Black))
                )
        );
        Check(
            radial.GetPixel(50, 50).Red > 240 && radial.GetPixel(98, 50).Red < 15,
            "radial radius"
        );
        using var conic = Render(
            new VStack()
                .Width(100)
                .Height(100)
                .BackgroundGradient(
                    Gradient.Conic(new(.5f, .5f), new(0, new(255, 0, 0)), new(1, new(0, 0, 255)))
                )
        );
        Check(
            conic.GetPixel(90, 50).Red > conic.GetPixel(10, 50).Red,
            "conic runs clockwise from twelve"
        );
        using var shadow = Render(
            new VStack()
                .Width(40)
                .Height(40)
                .Translate(20, 20)
                .BackgroundColor(Color.White)
                .Shadow(Color.Black, 0, 12, 12)
                .ClipToBounds(false)
        );
        Check(
            shadow.GetPixel(65, 45).Red == 0 && shadow.GetPixel(75, 45).Red == 255,
            "shadow offset and bounds"
        );
        using var source = new SKBitmap(2, 2);
        source.Erase(SKColors.Red);
        using var encoded = source.Encode(SKEncodedImageFormat.Png, 100);
        using var image = Render(
            new VStack()
                .Width(100)
                .Height(100)
                .CornerRadius(30)
                .BackgroundImage(ImageSource.FromBytes(encoded.ToArray()))
        );
        Check(
            image.GetPixel(50, 50).Red == 255
                && image.GetPixel(50, 50).Green == 0
                && image.GetPixel(0, 0).Green == 255,
            "background image respects rounded outline"
        );
        using var rich = Render(
            Text.Rich(
                    new TextRun("Red ", Foreground: new(255, 0, 0)),
                    new TextRun("Blue", Foreground: new(0, 0, 255), Weight: FontWeight.Bold)
                )
                .FontSize(24)
                .Width(80)
        );
        int red = 0,
            blue = 0,
            blueBottom = 0;
        for (int y = 0; y < 100; y++)
        for (int x = 0; x < 100; x++)
        {
            var pixel = rich.GetPixel(x, y);
            if (pixel.Red > 150 && pixel.Blue < 100)
                red++;
            if (pixel.Blue > 150 && pixel.Red < 100)
            {
                blue++;
                blueBottom = Math.Max(y, blueBottom);
            }
        }
        Check(
            red > 20 && blue > 20 && blueBottom > 30,
            "rich span colors survive wrapping onto the second baseline"
        );
        Console.WriteLine(
            "PASS gradients, rounded background image, outer shadow and wrapped rich text"
        );
    }

    private static SKBitmap Render(Element element)
    {
        var dispatcher = new Dispatcher();
        using var renderer = new SkiaRenderer();
        using var host = new RenderHost(
            new Root(
                new VStack(element).CrossAlignment(CrossAxisAlignment.Start).ClipToBounds(false)
            ),
            dispatcher,
            renderer
        );
        host.SetViewport(100, 100);
        host.RenderNow();
        var bitmap = new SKBitmap(100, 100);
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
