using System.Text.Json;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

internal static partial class Preview
{
    // Probe the actual app graph (including its NuGet.Config and target framework)
    // without applying a candidate reference to the user's project or assets file.
    private static async Task<(string Namespace, string Method)> InspectPackage(
        BindingsProject app,
        string dotnet,
        string id,
        string version,
        bool add,
        bool custom
    )
    {
        var scratch = Directory.CreateTempSubdirectory("dotnative-plugin-");
        try
        {
            var targets = Path.Combine(scratch.FullName, "Probe.targets");
            var condition = $"'$(MSBuildProjectFullPath)' == '{app.Project.Replace("'", "%27")}'";
            new XElement(
                "Project",
                new XElement(
                    "PropertyGroup",
                    new XAttribute("Condition", condition),
                    new XElement("RestoreOutputPath", scratch.FullName),
                    new XElement(
                        "MSBuildProjectExtensionsPath",
                        scratch.FullName + Path.DirectorySeparatorChar
                    ),
                    new XElement(
                        "NuGetLockFilePath",
                        Path.Combine(scratch.FullName, "packages.lock.json")
                    )
                ),
                add
                    ? new XElement(
                        "ItemGroup",
                        new XAttribute("Condition", condition),
                        new XElement(
                            "PackageReference",
                            new XAttribute("Include", id),
                            new XAttribute("Version", version)
                        )
                    )
                    : null
            ).Save(targets);
            var assets = Path.Combine(scratch.FullName, "project.assets.json");
            try
            {
                await Exec(
                    dotnet,
                    [
                        "restore",
                        app.Project,
                        "--verbosity",
                        "quiet",
                        "-p:CustomAfterMicrosoftCommonTargets=" + targets,
                    ],
                    app.Directory
                );
            }
            catch (InvalidOperationException) when (File.Exists(assets))
            {
                using var failed = JsonDocument.Parse(File.ReadAllBytes(assets));
                CheckPluginSdk(failed.RootElement);
                throw;
            }
            using var document = JsonDocument.Parse(File.ReadAllBytes(assets));
            var graph = document.RootElement;
            CheckPluginSdk(graph);
            // A missing exact version can otherwise resolve to a higher preview from another feed.
            if (
                !graph
                    .GetProperty("libraries")
                    .EnumerateObject()
                    .Any(p => p.Name.Equals(id + "/" + version, StringComparison.OrdinalIgnoreCase))
            )
                throw new InvalidDataException(
                    $"NuGet did not resolve {id}@{version}. Check the configured package feeds and version."
                );
            if (custom)
                return ("", "");
            var candidates = new HashSet<(string, string)>();
            var inspected = new HashSet<string>(StringComparer.Ordinal);
            foreach (var target in graph.GetProperty("targets").EnumerateObject())
            {
                foreach (var package in target.Value.EnumerateObject())
                {
                    if (
                        !package.Name.StartsWith(id + "/", StringComparison.OrdinalIgnoreCase)
                        || !package.Value.TryGetProperty("compile", out var compile)
                    )
                        continue;
                    var path = graph
                        .GetProperty("libraries")
                        .GetProperty(package.Name)
                        .GetProperty("path")
                        .GetString()!;
                    foreach (
                        var file in compile
                            .EnumerateObject()
                            .Where(f => f.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    )
                    {
                        var dll =
                            graph
                                .GetProperty("packageFolders")
                                .EnumerateObject()
                                .Select(f => Path.Combine(f.Name, path, file.Name))
                                .FirstOrDefault(File.Exists)
                            ?? throw new InvalidDataException(
                                $"Missing compile asset {file.Name} in {package.Name}."
                            );
                        if (inspected.Add(dll))
                            candidates.UnionWith(PackageRegistrations(dll));
                    }
                }
            }
            if (candidates.Count != 1)
                throw new ArgumentException(
                    $"Found {candidates.Count} service registrations for {id}. Specify --registration Namespace.AddMethod."
                );
            return candidates.Single();
        }
        finally
        {
            scratch.Delete(true);
        }
    }

    private static void CheckPluginSdk(JsonElement graph)
    {
        foreach (var target in graph.GetProperty("targets").EnumerateObject())
        foreach (var package in target.Value.EnumerateObject())
        {
            if (
                package.Name.StartsWith(
                    "DotNative.Plugins.Core/",
                    StringComparison.OrdinalIgnoreCase
                )
                || package.Value.TryGetProperty("dependencies", out var deps)
                    && deps.TryGetProperty("DotNative.Plugins.Core", out _)
            )
                throw new InvalidDataException(
                    $"DNPLUGIN003: {package.Name} uses the standalone DotNative.Plugins.Core SDK, which conflicts with DotNative framework types. Select a framework package that depends on DotNative or add its framework .csproj instead."
                );
        }
    }

    // Read CLI metadata only. Do not load the plugin or execute its initializers.
    private static IEnumerable<(string, string)> PackageRegistrations(string dll)
    {
        var reference = MetadataReference.CreateFromFile(dll);
        var compilation = CSharpCompilation.Create(
            "RegistrationProbe",
            references:
            [
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                reference,
            ]
        );
        if (compilation.GetAssemblyOrModuleSymbol(reference) is not IAssemblySymbol assembly)
            throw new InvalidDataException($"Cannot inspect {dll}.");
        return Visit(assembly.GlobalNamespace);

        static IEnumerable<(string, string)> Visit(INamespaceSymbol ns)
        {
            foreach (var child in ns.GetNamespaceMembers())
            foreach (var candidate in Visit(child))
                yield return candidate;
            foreach (
                var type in ns.GetTypeMembers()
                    .Where(t => t.IsStatic && t.DeclaredAccessibility == Accessibility.Public)
            )
            foreach (var m in type.GetMembers().OfType<IMethodSymbol>())
                if (
                    m.IsExtensionMethod
                    && !m.IsGenericMethod
                    && m.DeclaredAccessibility == Accessibility.Public
                    && m.Name.StartsWith("Add", StringComparison.Ordinal)
                    && m.Parameters.Length == 1
                    && m.Parameters[0].Type.ToDisplayString()
                        == "Microsoft.Extensions.DependencyInjection.IServiceCollection"
                )
                    yield return (ns.ToDisplayString(), m.Name);
        }
    }
}
