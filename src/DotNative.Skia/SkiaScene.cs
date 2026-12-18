using SkiaSharp;

namespace DotNative.Skia;

internal sealed record SkiaNode(
    uint Id,
    uint Parent,
    int Kind,
    bool Enabled,
    SKRect Bounds,
    float FontSize,
    float Radius,
    float Opacity,
    bool Clip,
    SKColor Background,
    SKColor Foreground,
    float PaddingLeft,
    float PaddingTop,
    string Text,
    float PaddingRight,
    SkiaTextStyle TextStyle,
    SKImage? Image,
    int ImageFit,
    SKColor? Tint,
    float BorderWidth,
    SKColor BorderColor,
    float TranslateX,
    float TranslateY,
    float ScaleX,
    float ScaleY,
    float Rotation,
    string Placeholder,
    SKColor PlaceholderColor,
    bool Password,
    int ScrollAxis,
    uint ScrollRevision,
    float ScrollOffset,
    uint LayoutObserver,
    uint FocusRevision,
    bool FocusRequested,
    SkiaBox Box,
    SkiaBackground BackgroundStyle,
    SkiaNode[] Runs,
    int Decoration,
    SKMatrix Projection,
    bool Multiline,
    TextInputOptions Input,
    bool RightToLeft = false,
    bool Mirrored = false
);

internal sealed record SkiaSceneNode(
    SkiaNode Node,
    int ParentIndex,
    SKMatrix Transform,
    SKMatrix Inverse,
    bool Invertible,
    bool Enabled
)
{
    /// <summary>Index one past this node's last descendant (nodes are in paint order).</summary>
    internal int SubtreeEnd { get; set; }
}

// One immutable geometry tree for painting and input, including ancestor transforms/clips.
internal sealed class SkiaScene
{
    private readonly SkiaSceneNode[] _nodes;
    private readonly Dictionary<uint, int> _index;
    internal static SkiaScene Empty { get; } = new([], []);

    private SkiaScene(SkiaSceneNode[] nodes, Dictionary<uint, int> index)
    {
        _nodes = nodes;
        _index = index;
    }

    internal ReadOnlySpan<SkiaSceneNode> Nodes => _nodes;

    internal static SKMatrix LocalTransform(SkiaNode node)
    {
        var center = new SKPoint(node.Bounds.MidX, node.Bounds.MidY);
        return SKMatrix.Concat(
            SKMatrix.CreateTranslation(center.X + node.TranslateX, center.Y + node.TranslateY),
            SKMatrix.Concat(
                SKMatrix.CreateRotationDegrees(node.Rotation),
                SKMatrix.Concat(
                    SKMatrix.CreateScale(node.ScaleX, node.ScaleY),
                    SKMatrix.Concat(
                        node.Projection,
                        SKMatrix.CreateTranslation(-center.X, -center.Y)
                    )
                )
            )
        );
    }

    internal static SkiaScene Create(IReadOnlyList<SkiaNode> nodes)
    {
        var result = new SkiaSceneNode[nodes.Count];
        var parents = new Dictionary<uint, int>();
        for (int i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            int parent = -1;
            if (node.Parent != 0 && !parents.TryGetValue(node.Parent, out parent))
                throw new InvalidDataException("Skia scene must visit parents before children.");
            var transform = LocalTransform(node);
            if (parent >= 0)
            {
                var ancestor = result[parent];
                var scroll =
                    ancestor.Node.Kind == 4
                        ? SKMatrix.CreateTranslation(
                            ancestor.Node.ScrollAxis == 1 ? -ancestor.Node.ScrollOffset : 0,
                            ancestor.Node.ScrollAxis == 0 ? -ancestor.Node.ScrollOffset : 0
                        )
                        : SKMatrix.Identity;
                transform = SKMatrix.Concat(ancestor.Transform, SKMatrix.Concat(scroll, transform));
            }
            bool invertible = transform.TryInvert(out var inverse);
            result[i] = new(
                node,
                parent,
                transform,
                inverse,
                invertible,
                node.Enabled && (parent < 0 || result[parent].Enabled)
            );
            if (!parents.TryAdd(node.Id, i))
                throw new InvalidDataException("Duplicate node in Skia scene.");
        }
        for (int i = result.Length - 1; i >= 0; i--)
        {
            var entry = result[i];
            entry.SubtreeEnd = Math.Max(entry.SubtreeEnd, i + 1);
            if (entry.ParentIndex >= 0)
                result[entry.ParentIndex].SubtreeEnd = Math.Max(
                    result[entry.ParentIndex].SubtreeEnd,
                    entry.SubtreeEnd
                );
        }
        return new(result, parents);
    }

    internal SkiaNode[] Snapshot() => _nodes.Select(n => n.Node).ToArray();

    internal SkiaSceneNode? Find(uint id) =>
        _index.TryGetValue(id, out var index) ? _nodes[index] : null;

    internal static bool Contains(SkiaNode node, SKPoint point)
    {
        if (!node.Bounds.Contains(point))
            return false;
        using var outline = SkiaBoxPainter.Outline(node);
        using var builder = new SKPathBuilder();
        builder.AddRoundRect(outline);
        using var path = builder.Detach();
        return path.Contains(point.X, point.Y);
    }

    internal uint HitTest(float x, float y, int kind = 3)
    {
        if (!float.IsFinite(x) || !float.IsFinite(y))
            return 0;
        for (int i = _nodes.Length - 1; i >= 0; i--)
        {
            var entry = _nodes[i];
            if (
                (kind == 0 ? entry.Node.Kind is not (3 or 5) : entry.Node.Kind != kind)
                || !entry.Invertible
                || !Contains(entry.Node, entry.Inverse.MapPoint(x, y))
            )
                continue;
            bool visible = true;
            for (int ancestor = i; ancestor >= 0; ancestor = _nodes[ancestor].ParentIndex)
            {
                var clip = _nodes[ancestor];
                if (
                    !clip.Invertible
                    || clip.Node.Opacity <= 0
                    || (clip.Node.Clip || clip.Node.Kind == 4)
                        && !Contains(clip.Node, clip.Inverse.MapPoint(x, y))
                )
                {
                    visible = false;
                    break;
                }
            }
            if (visible)
                return entry.Enabled ? entry.Node.Id : 0;
        }
        return 0;
    }
}
