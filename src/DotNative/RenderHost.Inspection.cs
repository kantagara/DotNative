using System.Runtime.CompilerServices;

namespace DotNative;

internal sealed record InspectionSource(string File, int Line, string Member);

public static class PreviewSourceExtensions
{
    /// <summary>Expose the caller file name, line and member to the preview inspector.
    /// Guard calls with DOTNATIVE_REMOTE_PREVIEW to keep caller paths out of shipping assemblies.</summary>
    public static T TrackSource<T>(
        this T node,
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0,
        [CallerMemberName] string member = ""
    )
        where T : Node
    {
        ArgumentNullException.ThrowIfNull(node);
        var name = Path.GetFileName(file.Replace('\\', '/'));
        if (line <= 0 || name.Length is 0 or > 255 || member.Length is 0 or > 255)
            return node;
        return (T)(node with { SourceMarker = new(name, line, member) });
    }
}

// Only the managed development host requests these. Never copy callback objects,
// displayed text, accessibility labels, keys or editable values into the report.
internal sealed record InspectionNode(
    uint Id,
    uint? Parent,
    int Order,
    string Kind,
    string? Owner,
    float Padding,
    float Spacing,
    float CornerRadius,
    int ZIndex,
    InspectionSource? Source
);

public sealed partial class RenderHost
{
    internal List<InspectionNode> CaptureInspection()
    {
        VerifyUsable();
        var nodes = new List<InspectionNode>();
        if (_current is not null && _resolved is not null)
            Visit(_current, _resolved, null, 0, null);
        return nodes;

        void Visit(
            Snapshot entry,
            ElementResolver.Entry source,
            uint? parent,
            int order,
            string? owner
        )
        {
            if (nodes.Count >= 8192)
                throw new InvalidOperationException("The inspection limit is 8192 mounted nodes.");
            while (source.Source is not Node)
            {
                if (source.Source is Component component)
                    owner = component.GetType().Name;
                source = source.Children.Single();
            }
            var node = entry.Node;
            nodes.Add(
                new(
                    entry.Id,
                    parent,
                    order,
                    node.GetType().Name,
                    owner,
                    node.Style.Padding,
                    node.Layout.Gap,
                    node.Style.CornerRadius,
                    node.ZIndex,
                    node.SourceMarker
                )
            );
            for (int i = 0; i < entry.Children.Length; i++)
                Visit(entry.Children[i], source.Children[i], entry.Id, i, owner);
        }
    }
}
