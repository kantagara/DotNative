using SkiaSharp;

namespace DotNative.Skia;

internal sealed record SkiaBox(float[] Corners, float[] Widths, SKColor[] Colors, int[] Styles);

internal static class SkiaBoxPainter
{
    internal static SKRoundRect Outline(SkiaNode node)
    {
        var outline = new SKRoundRect();
        outline.SetRectRadii(
            node.Bounds,
            node.Box.Corners.Select(r => new SKPoint(r, r)).ToArray()
        );
        return outline;
    }

    internal static void DrawBorder(SKCanvas canvas, SkiaNode node)
    {
        var b = node.Bounds;
        SKPoint[] corners =
        [
            new(b.Left, b.Top),
            new(b.Right, b.Top),
            new(b.Right, b.Bottom),
            new(b.Left, b.Bottom),
        ];
        // Border order in the protocol is left, top, right, bottom.
        int[] edges = [3, 0, 1, 2];
        for (int side = 0; side < 4; side++)
        {
            float width = node.Box.Widths[side];
            if (width <= 0 || node.Box.Colors[side].Alpha == 0)
                continue;
            using var builder = new SKPathBuilder();
            builder.MoveTo(b.MidX, b.MidY);
            builder.LineTo(corners[edges[side]]);
            builder.LineTo(corners[(edges[side] + 1) % 4]);
            builder.Close();
            using var wedge = builder.Detach();
            int save = canvas.Save();
            try
            {
                canvas.ClipPath(wedge, SKClipOperation.Intersect, true);
                using var outline = Outline(node);
                // Stroke centered on the outer contour and clip inward: exact outer corners,
                // independently specified sides and transparent gaps (e.g. a busy spinner).
                canvas.ClipRoundRect(outline, SKClipOperation.Intersect, true);
                using var effect = node.Box.Styles[side] switch
                {
                    1 => SKPathEffect.CreateDash([width * 3, width * 3], 0),
                    2 => SKPathEffect.CreateDash([width, width], 0),
                    _ => null,
                };
                using var paint = new SKPaint
                {
                    IsAntialias = true,
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = width * 2,
                    Color = node.Box.Colors[side],
                    PathEffect = effect,
                };
                canvas.DrawRoundRect(outline, paint);
            }
            finally
            {
                canvas.RestoreToCount(save);
            }
        }
    }
}
