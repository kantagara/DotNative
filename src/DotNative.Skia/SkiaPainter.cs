using SkiaSharp;

namespace DotNative.Skia;

// Paints the scene in order. Paints are reused across nodes and frames. Nodes
// outside the current clip are skipped, and a clipping subtree outside it is
// skipped whole.
internal sealed class SkiaPainter(SkiaTextRenderer text) : IDisposable
{
    private readonly SKPaint _fill = new() { IsAntialias = true };
    private readonly SKPaint _layer = new();
    private readonly SKPaint _image = new() { IsAntialias = true };
    private static readonly SKSamplingOptions Linear = new(SKFilterMode.Linear);

    internal void Draw(SKCanvas canvas, SkiaScene scene, SkiaEditingState? editing)
    {
        int index = 0;
        while (index < scene.Nodes.Length)
            DrawSubtree(canvas, scene, ref index, editing);
    }

    private void DrawSubtree(
        SKCanvas canvas,
        SkiaScene scene,
        ref int index,
        SkiaEditingState? editing
    )
    {
        var entry = scene.Nodes[index++];
        var node = entry.Node;
        int end = entry.SubtreeEnd;
        if (node.Opacity <= 0)
        {
            // A fully transparent group paints nothing, descendants included.
            index = end;
            return;
        }
        int save = canvas.Save();
        try
        {
            var transform = SkiaScene.LocalTransform(node);
            canvas.Concat(in transform);
            bool clips = node.Clip || node.Kind == 4;
            bool visible = !canvas.QuickReject(Reach(node, clips));
            if (!visible && clips)
            {
                index = end;
                return;
            }
            if (node.Opacity < 1)
            {
                _layer.Color = SKColors.White.WithAlpha(
                    (byte)Math.Clamp(node.Opacity * 255, 0, 255)
                );
                canvas.SaveLayer(_layer);
            }
            using var outline = SkiaBoxPainter.Outline(node);
            if (clips)
                canvas.ClipRoundRect(outline, SKClipOperation.Intersect, true);
            if (visible)
                DrawSelf(canvas, node, outline, editing);
            int childrenSave = canvas.Save();
            if (node.Kind == 4)
                canvas.Translate(
                    node.ScrollAxis == 1 ? -node.ScrollOffset : 0,
                    node.ScrollAxis == 0 ? -node.ScrollOffset : 0
                );
            while (index < end)
                DrawSubtree(canvas, scene, ref index, editing);
            canvas.RestoreToCount(childrenSave);
            if (visible)
                SkiaBoxPainter.DrawBorder(canvas, node);
        }
        finally
        {
            canvas.RestoreToCount(save);
        }
    }

    // Everything this node paints itself, in local coordinates. Borders stay
    // inside the outline; shadows and unclipped text may extend past the bounds.
    private SKRect Reach(SkiaNode node, bool clips)
    {
        if (clips)
            return node.Bounds;
        var reach = node.Kind is 2 or 3 ? text.Reach(node) : node.Bounds;
        var style = node.BackgroundStyle;
        if (style.ShadowColor.Alpha != 0)
        {
            var shadow = node.Bounds;
            shadow.Offset(style.ShadowX, style.ShadowY);
            shadow.Inflate(style.ShadowBlur * 3 + 1, style.ShadowBlur * 3 + 1);
            reach.Union(shadow);
        }
        return reach;
    }

    private void DrawSelf(
        SKCanvas canvas,
        SkiaNode node,
        SKRoundRect outline,
        SkiaEditingState? editing
    )
    {
        SkiaBackgroundPainter.DrawShadow(canvas, node, outline);
        if (node.Background.Alpha != 0)
        {
            _fill.Color = node.Background;
            canvas.DrawRoundRect(outline, _fill);
        }
        SkiaBackgroundPainter.DrawGradient(canvas, node, outline);
        if (node.BackgroundStyle.Image is { } backgroundImage)
        {
            int backgroundSave = canvas.Save();
            try
            {
                canvas.ClipRoundRect(outline, SKClipOperation.Intersect, true);
                DrawImage(canvas, node.Bounds, node.BackgroundStyle.Fit, null, backgroundImage);
            }
            finally
            {
                canvas.RestoreToCount(backgroundSave);
            }
        }
        if (node.Image is { } image)
        {
            int imageSave = canvas.Save();
            // Opted-in images (for example directional icons) flip in RTL.
            if (node.Mirrored)
                canvas.Scale(-1, 1, node.Bounds.MidX, node.Bounds.MidY);
            DrawImage(canvas, node.Bounds, node.ImageFit, node.Tint, image);
            canvas.RestoreToCount(imageSave);
        }
        if (node.Kind is 2 or 3 or 5)
        {
            _fill.Color = node.Foreground;
            if (node.Kind == 5)
                text.DrawInput(canvas, node, _fill, editing?.Id == node.Id ? editing : null);
            else
                text.Draw(canvas, node, _fill);
        }
    }

    private void DrawImage(SKCanvas canvas, SKRect bounds, int fit, SKColor? tint, SKImage image)
    {
        float sx = bounds.Width / image.Width,
            sy = bounds.Height / image.Height;
        float scale = fit switch
        {
            1 => Math.Max(sx, sy),
            3 => 1,
            4 => Math.Min(1, Math.Min(sx, sy)),
            _ => Math.Min(sx, sy),
        };
        float width = fit == 2 ? bounds.Width : image.Width * scale;
        float height = fit == 2 ? bounds.Height : image.Height * scale;
        var destination = SKRect.Create(
            bounds.MidX - width / 2,
            bounds.MidY - height / 2,
            width,
            height
        );
        using var filter = tint is { } color
            ? SKColorFilter.CreateBlendMode(color, SKBlendMode.SrcIn)
            : null;
        _image.ColorFilter = filter;
        int save = canvas.Save();
        try
        {
            canvas.ClipRect(bounds);
            canvas.DrawImage(image, destination, Linear, _image);
        }
        finally
        {
            canvas.RestoreToCount(save);
            _image.ColorFilter = null;
        }
    }

    public void Dispose()
    {
        _fill.Dispose();
        _layer.Dispose();
        _image.Dispose();
    }
}
