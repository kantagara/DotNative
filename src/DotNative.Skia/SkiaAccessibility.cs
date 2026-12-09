using SkiaSharp;

namespace DotNative.Skia;

public enum SkiaAccessibilityRole
{
    Text,
    Button,
    TextField,
    ScrollView,
    Image,
}

public sealed record SkiaAccessibilityNode(
    uint Id,
    SkiaAccessibilityRole Role,
    string Label,
    string Value,
    SKRect Bounds,
    bool Enabled,
    bool Password
);

public sealed partial class SkiaRenderer
{
    /// <summary>Visible semantics in paint order, clipped to ancestor viewports. Password text is never exported.</summary>
    public IReadOnlyList<SkiaAccessibilityNode> AccessibilityNodes(RenderHost? host = null)
    {
        Verify();
        var labels = host?.GetAccessibilityLabels();
        var semantics = host?.GetAccessibilitySemantics();
        var result = new List<SkiaAccessibilityNode>();
        var nodes = _scene.Nodes;
        for (int i = 0; i < nodes.Length; i++)
        {
            var entry = nodes[i];
            var node = entry.Node;
            if (node.Kind is not (2 or 3 or 4 or 5 or 8) || !entry.Invertible)
                continue;
            var bounds = entry.Transform.MapRect(node.Bounds);
            bool visible = true;
            for (int j = i; j >= 0; j = nodes[j].ParentIndex)
            {
                var ancestor = nodes[j];
                if (
                    ancestor.Node.Opacity <= 0
                    || !ancestor.Invertible
                    || semantics is not null
                        && semantics.TryGetValue(ancestor.Node.Id, out var hidden)
                        && hidden.IsHidden
                )
                {
                    visible = false;
                    break;
                }
                if (ancestor.Node.Clip || ancestor.Node.Kind == 4)
                {
                    bounds.Intersect(ancestor.Transform.MapRect(ancestor.Node.Bounds));
                    if (bounds.IsEmpty)
                    {
                        visible = false;
                        break;
                    }
                }
            }
            if (!visible || bounds.IsEmpty)
                continue;
            string label =
                labels is not null && labels.TryGetValue(node.Id, out var spoken) ? spoken
                : node.Kind == 5 ? node.Placeholder
                : node.Text;
            if (node.Kind == 4 && string.IsNullOrWhiteSpace(label))
                label = "Scrollable content";
            if (node.Kind == 8 && string.IsNullOrWhiteSpace(label))
                continue; // Decorative image.

            if (node.Kind == 3 && label.Length == 0 && entry.ParentIndex >= 0)
            {
                // Composite buttons commonly place their label beside the transparent hit target.
                uint parent = nodes[entry.ParentIndex].Node.Id;
                label = string.Join(
                    " ",
                    _scene
                        .Snapshot()
                        .Where(n => n.Parent == parent && n.Kind == 2)
                        .Select(n => n.Text)
                );
            }
            result.Add(
                new(
                    node.Id,
                    node.Kind == 3 ? SkiaAccessibilityRole.Button
                        : node.Kind == 5 ? SkiaAccessibilityRole.TextField
                        : node.Kind == 4 ? SkiaAccessibilityRole.ScrollView
                        : node.Kind == 8 ? SkiaAccessibilityRole.Image
                        : SkiaAccessibilityRole.Text,
                    label,
                    node.Kind == 5 && !node.Password ? node.Text
                        : semantics is not null && semantics.TryGetValue(node.Id, out var described)
                            ? described.Value
                        : "",
                    bounds,
                    entry.Enabled,
                    node.Password
                )
            );
        }
        return result;
    }

    /// <summary>Move the specified accessible scroll container by one viewport page.</summary>
    public bool AccessibilityScroll(RenderHost host, uint id, bool forward)
    {
        Verify();
        var node = AccessibilityNodes(host)
            .FirstOrDefault(n =>
                n.Id == id && n.Enabled && n.Role == SkiaAccessibilityRole.ScrollView
            );
        var entry = _scene.Find(id);
        if (node is null || entry is null)
            return false;
        float page = entry.Node.ScrollAxis == 1 ? node.Bounds.Width : node.Bounds.Height;
        return ScrollNodeBy(host, id, (forward ? 1 : -1) * page * .8f);
    }

    public bool AccessibilityActivate(RenderHost host, uint id)
    {
        Verify();
        var node = AccessibilityNodes(host).FirstOrDefault(n => n.Id == id && n.Enabled);
        if (node is null)
            return false;
        if (node.Role == SkiaAccessibilityRole.TextField)
        {
            SetFocus(host, id);
            return true;
        }
        return node.Role == SkiaAccessibilityRole.Button && host.DispatchClick(id);
    }
}
