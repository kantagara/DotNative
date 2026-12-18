using System.Numerics;

namespace DotNative.Studio;

// Positions are stored in canvas units. Moving the camera never edits source.
internal readonly record struct FlowViewport(float Scale, Vector2 Offset)
{
    internal static FlowViewport Default => new(1, Vector2.Zero);

    internal Vector2 Screen(Vector2 p) => p * Scale + Offset;

    internal FlowViewport Pan(Vector2 delta) => this with { Offset = Offset + delta };

    internal FlowViewport Zoom(float factor, Vector2 anchor)
    {
        var scale = Math.Clamp(Scale * factor, .35f, 3f);
        return new(scale, anchor - (anchor - Offset) * (scale / Scale));
    }

    internal static int Drop(Vector2 point, Vector2[] centers, float w, float h)
    {
        for (int i = 0; i < centers.Length; i++)
        {
            var d = Vector2.Abs(centers[i] - point);
            if (d.X <= w / 2 && d.Y <= h / 2)
                return i;
        }
        return -1;
    }
}
