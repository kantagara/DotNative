using System.Xml;
using System.Xml.Linq;

namespace DotNative.Tooling;

public sealed record ProjectInfo(
    string Name,
    string? TargetFramework,
    string? Renderer,
    string? PackageVersion
);

public static class ProjectDiscovery
{
    public static string Resolve(string path)
    {
        string full = Path.GetFullPath(path);
        if (File.Exists(full) && full.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            return full;
        var files = Directory.EnumerateFiles(full, "*.csproj").Take(2).ToArray();
        return files.Length == 1
            ? files[0]
            : throw new ArgumentException(
                "Choose an app directory containing one csproj with --project."
            );
    }

    // Inspect declared values without evaluating MSBuild, imports or property functions.
    public static ProjectInfo Inspect(string path)
    {
        var file = Resolve(path);
        if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Select the actual project file instead of a link.");
        using var stream = File.OpenRead(file);
        using var reader = XmlReader.Create(
            stream,
            new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                MaxCharactersInDocument = 1024 * 1024,
            }
        );
        var root = XElement.Load(reader);
        var ns = root.Name.Namespace;
        string? Property(string name) =>
            root.Elements(ns + "PropertyGroup").Elements(ns + name).FirstOrDefault()?.Value;
        var package = root.Elements(ns + "ItemGroup")
            .Elements(ns + "PackageReference")
            .FirstOrDefault(p => (string?)p.Attribute("Include") is "DotNative.App" or "DotNative");
        return new(
            Path.GetFileNameWithoutExtension(file),
            Property("TargetFramework") ?? Property("TargetFrameworks"),
            Property("DotNativeRenderer"),
            (string?)package?.Attribute("Version") ?? package?.Element(ns + "Version")?.Value
        );
    }
}
