using System.Security.Cryptography;
using System.Xml.Linq;

internal static partial class Preview
{
    // Only a packed SDK carries the release checksums. A checkout always builds its own code.
    private static async Task<string?> Renderer(
        string target,
        string file,
        string? pluginArchive = null,
        string dotnet = "dotnet"
    )
    {
        var manifest = Path.Combine(Root, "renderers", target, file + ".sha256");
        if (pluginArchive is not null || !File.Exists(manifest))
            return null;

        var id = "DotNative.Runtime." + target;
        var cache = Path.Combine(Root, "artifacts", "renderers");
        var packages = Path.Combine(cache, "packages");
        var asset = Path.Combine(
            packages,
            id.ToLowerInvariant(),
            CliVersion.ToLowerInvariant(),
            "native",
            file
        );
        if (!File.Exists(asset))
        {
            // PackageDownload restores just the target, without importing any build targets.
            var work = Directory.CreateTempSubdirectory("dotnative-restore-");
            try
            {
                var project = Path.Combine(work.FullName, "Renderer.csproj");
                new XDocument(
                    new XElement(
                        "Project",
                        new XAttribute("Sdk", "Microsoft.NET.Sdk"),
                        new XElement("PropertyGroup", new XElement("TargetFramework", "net10.0")),
                        new XElement(
                            "ItemGroup",
                            new XElement(
                                "PackageDownload",
                                new XAttribute("Include", id),
                                new XAttribute("Version", $"[{CliVersion}]")
                            )
                        )
                    )
                ).Save(project);
                await Exec(dotnet, ["restore", project, "--packages", packages]);
            }
            finally
            {
                work.Delete(true);
            }
        }
        using (var stream = File.OpenRead(asset))
        {
            var hash = Convert.ToHexString(SHA256.HashData(stream));
            if (!hash.Equals(File.ReadAllText(manifest).Trim(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(
                    $"Unexpected {file} in {id} {CliVersion}. Clear {packages} and retry."
                );
        }
        Console.WriteLine($"[build] Using prebuilt {target}/{file}.");
        return asset;
    }
}
