using SkiaSharp;

namespace DotNative.Skia;

internal sealed record SkiaBackground(
    SkiaGradient? Gradient,
    SKImage? Image,
    int Fit,
    SKColor ShadowColor,
    float ShadowBlur,
    float ShadowX,
    float ShadowY
);

internal sealed record SkiaGradient(
    int Kind,
    SKPoint Start,
    SKPoint End,
    SKColor[] Colors,
    float[] Offsets
);

internal static class SkiaBackgroundPainter
{
    internal static void DrawGradient(SKCanvas canvas, SkiaNode node, SKRoundRect outline)
    {
        if (
            node.BackgroundStyle.Gradient is not { } gradient
            || node.Bounds.Width <= 0
            || node.Bounds.Height <= 0
        )
            return;
        SKPoint Point(SKPoint value) =>
            new(
                node.Bounds.Left + value.X * node.Bounds.Width,
                node.Bounds.Top + value.Y * node.Bounds.Height
            );
        var center = Point(gradient.Start);
        using var shader = gradient.Kind switch
        {
            0 => SKShader.CreateLinearGradient(
                center,
                Point(gradient.End),
                gradient.Colors,
                gradient.Offsets,
                SKShaderTileMode.Clamp
            ),
            1 => SKShader.CreateRadialGradient(
                center,
                gradient.End.X * Math.Min(node.Bounds.Width, node.Bounds.Height),
                gradient.Colors,
                gradient.Offsets,
                SKShaderTileMode.Clamp
            ),
            2 => SKShader.CreateSweepGradient(
                center,
                gradient.Colors,
                gradient.Offsets,
                SKMatrix.CreateRotationDegrees(-90, center.X, center.Y)
            ),
            _ => throw new InvalidDataException("Unknown gradient kind."),
        };
        using var paint = new SKPaint { IsAntialias = true, Shader = shader };
        canvas.DrawRoundRect(outline, paint);
    }

    internal static void DrawShadow(SKCanvas canvas, SkiaNode node, SKRoundRect outline)
    {
        var shadow = node.BackgroundStyle;
        if (shadow.ShadowColor.Alpha == 0)
            return;
        using var blur =
            shadow.ShadowBlur > 0
                ? SKMaskFilter.CreateBlur(SKBlurStyle.Normal, shadow.ShadowBlur)
                : null;
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Color = shadow.ShadowColor,
            MaskFilter = blur,
        };
        int save = canvas.Save();
        try
        {
            canvas.Translate(shadow.ShadowX, shadow.ShadowY);
            canvas.DrawRoundRect(outline, paint);
        }
        finally
        {
            canvas.RestoreToCount(save);
        }
    }
}
