using DotNative;
using DotNative.Skia;
using SkiaSharp;

internal static class SceneConsistencyTests
{
    internal static void Run()
    {
        var dispatcher = new Dispatcher();
        var component = new Clipped();
        using var renderer = new SkiaRenderer();
        using var host = new RenderHost(component, dispatcher, renderer);
        host.SetViewport(200, 120);
        host.RenderNow();
        Check(renderer.HitTest(90, 10) == 0, "ancestor clip excludes button input");
        Check(Pixel(renderer, 90, 10) == SKColors.White, "ancestor clip excludes button paint");
        component.Clip.Value = false;
        dispatcher.Drain();
        Check(renderer.HitTest(90, 10) != 0, "updated scene removes ancestor input clip");
        Check(Pixel(renderer, 90, 10) == SKColors.Red, "updated scene removes ancestor paint clip");
        component.Show.Value = false;
        dispatcher.Drain();
        Check(renderer.HitTest(10, 10) == 0, "removed button leaves no stale hit target");
        Check(
            Pixel(renderer, 10, 10) == SKColors.White,
            "removed button leaves no stale painted node"
        );

        var layers = new Layered();
        using var overlap = new SkiaRenderer();
        using var overlapHost = new RenderHost(layers, dispatcher, overlap);
        overlapHost.SetViewport(200, 120);
        overlapHost.RenderNow();
        Check(Pixel(overlap, 10, 10) == SKColors.Blue, "top button paints over lower button");
        Check(overlap.HitTest(10, 10) == 0, "disabled top button does not expose lower button");
        layers.Enabled.Value = true;
        dispatcher.Drain();
        Check(overlap.Click(overlapHost, 10, 10), "top button handles click when enabled");
        Check(layers.TopClicks == 1 && layers.BottomClicks == 0, "input matches paint order");
        Console.WriteLine(
            "PASS scene consistency: clipping, invalidation, removal, overlap and disabled hit targets"
        );
    }

    private static SKColor Pixel(SkiaRenderer renderer, int x, int y)
    {
        using var surface = SKSurface.Create(new SKImageInfo(200, 120));
        surface.Canvas.Clear(SKColors.White);
        renderer.Draw(surface.Canvas);
        using var image = surface.Snapshot();
        using var bitmap = SKBitmap.FromImage(image);
        return bitmap.GetPixel(x, y);
    }

    private static void Check(bool value, string message)
    {
        if (!value)
            throw new Exception(message);
    }

    private sealed class Clipped : Component
    {
        internal readonly State<bool> Clip = new(true);
        internal readonly State<bool> Show = new(true);

        public override Element Build() =>
            new VStack(
                new Container(
                    Show.Value
                        ? new Button("", () => { })
                            .Width(100)
                            .Height(60)
                            .BackgroundColor(new Color(255, 0, 0))
                        : null
                )
                    .Width(60)
                    .Height(40)
                    .ClipToBounds(Clip.Value)
            );
    }

    private sealed class Layered : Component
    {
        internal readonly State<bool> Enabled = new(false);
        internal int TopClicks,
            BottomClicks;

        public override Element Build() =>
            new VStack(
                new Button("", () => BottomClicks++)
                    .Width(100)
                    .Height(60)
                    .Position(PositionMode.Absolute)
                    .Left(0)
                    .Top(0)
                    .BackgroundColor(new Color(255, 0, 0)),
                new Button("", () => TopClicks++)
                    .Width(100)
                    .Height(60)
                    .Position(PositionMode.Absolute)
                    .Left(0)
                    .Top(0)
                    .BackgroundColor(new Color(0, 0, 255))
                    .Enabled(Enabled.Value)
            );
    }
}
