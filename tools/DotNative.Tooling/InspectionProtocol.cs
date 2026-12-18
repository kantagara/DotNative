using System.Security.Cryptography;
using System.Text;

namespace DotNative.Tooling;

public sealed record LayoutBox(float X, float Y, float Width, float Height);

public sealed record PreviewSource(string File, int Line, string Member);

public sealed record PreviewNode(
    uint Id,
    uint? Parent,
    int Order,
    string Kind,
    string? Owner,
    float Padding,
    float Spacing,
    float CornerRadius,
    int ZIndex,
    LayoutBox Bounds,
    PreviewSource? Source = null
);

public sealed record PreviewSnapshot(
    string SessionId,
    string Platform,
    string Revision,
    PreviewNode[] Nodes,
    uint? SelectedId = null
);

internal static class InspectionProtocol
{
    internal const int MaxBytes = 4 * 1024 * 1024;

    internal static string? Endpoint(string? project)
    {
        var label = Environment.GetEnvironmentVariable("DOTNATIVE_INSPECT");
        if (string.IsNullOrWhiteSpace(label) || string.IsNullOrWhiteSpace(project))
            return null;
        var path = Path.GetFullPath(project);
        if (OperatingSystem.IsWindows())
            path = path.ToUpperInvariant();
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(path + "\0" + label));
        return "dn-inspect-" + Convert.ToHexString(digest, 0, 16);
    }
}
