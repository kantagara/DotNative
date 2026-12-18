using System.Text.Json;
using System.Xml.Linq;

internal static partial class Preview
{
    private static async Task<AppleDependencies.Plan> IncludeLegacyAppleResources(
        AppleDependencies.Plan plan,
        string[] paths,
        string output
    )
    {
        var frameworks = plan.FrameworkPaths.ToList();
        var bundles = plan.BundleInputs.ToDictionary(b => b.Destination, StringComparer.Ordinal);
        void Add(AppleDependencies.BundleInput input)
        {
            if (
                bundles.TryGetValue(input.Destination, out var prior)
                && prior.Source != input.Source
            )
                throw new InvalidDataException(
                    "Conflicting Apple SDK resource: " + input.Destination
                );
            bundles[input.Destination] = input;
        }
        foreach (
            var framework in paths
                .SelectMany(p => Directory.GetDirectories(p, "*.framework"))
                .Distinct()
        )
        {
            if (frameworks.Contains(framework))
                continue;
            var name = Path.GetFileNameWithoutExtension(framework);
            var binary = Path.Combine(framework, name);
            var header = await Capture("xcrun", ["otool", "-hv", binary]);
            if (System.Text.RegularExpressions.Regex.IsMatch(header, @"\bDYLIB\b"))
            {
                frameworks.Add(framework); // NativeReference lets the SDK embed and sign dynamic frameworks.
                Add(new(framework, "Frameworks/" + Path.GetFileName(framework), true));
                continue;
            }
            foreach (
                var resource in Directory.GetDirectories(
                    framework,
                    "*.bundle",
                    SearchOption.AllDirectories
                )
            )
                if (
                    !Path.GetRelativePath(framework, resource)
                        .Split(Path.DirectorySeparatorChar)
                        .SkipLast(1)
                        .Any(p => p.EndsWith(".bundle"))
                )
                    Add(new(resource, Path.GetFileName(resource)));
            var privacy = Path.Combine(framework, "PrivacyInfo.xcprivacy");
            if (!File.Exists(privacy))
                continue;
            var wrapper = Path.Combine(output, "legacy-privacy", name + "_DotNativePrivacy.bundle");
            Directory.CreateDirectory(wrapper);
            var destination = Path.Combine(wrapper, "PrivacyInfo.xcprivacy");
            if (File.Exists(destination))
                File.SetAttributes(destination, FileAttributes.Normal);
            File.Copy(privacy, destination, true);
            File.SetAttributes(destination, FileAttributes.Normal);
            new XDocument(
                new XElement(
                    "plist",
                    new XAttribute("version", "1.0"),
                    new XElement(
                        "dict",
                        new XElement("key", "CFBundleIdentifier"),
                        new XElement("string", "org.dotnative.privacy." + name),
                        new XElement("key", "CFBundlePackageType"),
                        new XElement("string", "BNDL")
                    )
                )
            ).Save(Path.Combine(wrapper, "Info.plist"));
            Add(new(wrapper, Path.GetFileName(wrapper)));
        }
        return plan with
        {
            FrameworkPaths = frameworks.ToArray(),
            BundleInputs = bundles.Values.ToArray(),
        };
    }

    // Source plugins can declare SDK fetch hooks/search paths in buildTransitive
    // rather than apple-dependencies.json. Evaluate their actual MSBuild conditions.
    private static async Task<(string[] Paths, string[] Frameworks)> ResolveApplePluginTargets(
        IReadOnlyList<PluginProject> plugins,
        string output,
        string rid
    )
    {
        var imports = plugins
            .SelectMany(p =>
            {
                var folder = Path.Combine(p.Directory, "buildTransitive");
                return Directory.Exists(folder) ? Directory.GetFiles(folder, "*.targets") : [];
            })
            .Distinct()
            .ToArray();
        if (imports.Length == 0)
            return ([], []);
        var project = Path.Combine(output, "ApplePluginInputs.proj");
        new XDocument(
            new XElement(
                "Project",
                new XElement(
                    "PropertyGroup",
                    new XElement("RuntimeIdentifier", rid),
                    new XElement("DotNativeSourceRoot", Root),
                    new XElement("TargetFramework", "net10.0")
                ),
                imports.Select(path => new XElement("Import", new XAttribute("Project", path))),
                new XElement("Target", new XAttribute("Name", "StageDotNativeLinkInputs"))
            )
        ).Save(project);
        await Exec("dotnet", ["msbuild", project, "-nologo", "-t:StageDotNativeLinkInputs"]);
        using var data = JsonDocument.Parse(
            await Capture(
                "dotnet",
                [
                    "msbuild",
                    project,
                    "-nologo",
                    "-getItem:DotNativeAppleFrameworkSearchPath,DotNativeNativeFramework",
                ]
            )
        );
        var items = data.RootElement.GetProperty("Items");
        var paths = items
            .GetProperty("DotNativeAppleFrameworkSearchPath")
            .EnumerateArray()
            .Select(item => item.GetProperty("FullPath").GetString()!)
            .Distinct()
            .ToArray();
        foreach (var path in paths)
            if (!Directory.Exists(path))
                throw new DirectoryNotFoundException(
                    "Apple plugin SDK path was not produced by its build hook: " + path
                );
        var frameworks = items
            .GetProperty("DotNativeNativeFramework")
            .EnumerateArray()
            .Select(item => item.GetProperty("Identity").GetString()!)
            .Distinct()
            .ToArray();
        return (paths, frameworks);
    }
}
