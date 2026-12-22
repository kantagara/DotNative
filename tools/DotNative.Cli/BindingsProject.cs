using System.Text.RegularExpressions;
using System.Xml.Linq;

internal sealed record BindingsProject(
    string Directory,
    string Project,
    string Name,
    string Startup,
    string ApplicationId
);

internal static partial class Preview
{
    // Resolve parent symlinks before counting ".." segments (e.g. /tmp on macOS).
    private static string PhysicalProjectPath(string path)
    {
        var file = new FileInfo(path);
        var parents = new Stack<string>();
        var directory = file.Directory!;
        while (directory.Parent is { } parent)
        {
            parents.Push(directory.Name);
            directory = parent;
        }
        while (parents.TryPop(out var segment))
        {
            var next = new DirectoryInfo(Path.Combine(directory.FullName, segment));
            directory = next.ResolveLinkTarget(true) as DirectoryInfo ?? next;
        }
        return Path.Combine(directory.FullName, file.Name);
    }

    private static BindingsProject ReadBindingsProject(string path)
    {
        path = Path.GetFullPath(path);
        if (Directory.Exists(path))
            path = Directory.GetFiles(path, "*.csproj").Single();
        path = PhysicalProjectPath(path);
        var doc = XDocument.Load(path);
        string Property(string name, string fallback) =>
            doc.Descendants(name).FirstOrDefault()?.Value ?? fallback;
        var name = Property("AssemblyName", Path.GetFileNameWithoutExtension(path));
        var startup = Property(
            "DotNativeStartupType",
            Property("RootNamespace", name) + ".Program"
        );
        var id = Property("ApplicationId", "com.dotnative." + name.ToLowerInvariant());
        if (
            !Regex.IsMatch(name, "^[A-Za-z_][A-Za-z0-9_.]*$")
            || !Regex.IsMatch(startup, "^[A-Za-z_][A-Za-z0-9_.]*$")
            || !Regex.IsMatch(id, "^[A-Za-z][A-Za-z0-9_.]+$")
        )
            throw new ArgumentException(
                "Invalid bindings assembly name, startup type or application ID."
            );
        return new(Path.GetDirectoryName(path)!, path, name, startup, id);
    }

    /// <summary>
    /// Builds the application's own project instead of a reconstruction, so its
    /// Directory.Build.props chain, MSBuild properties in paths, analyzers,
    /// resources and imports all apply. Generated MSBuild hooks add the bindings
    /// configuration; both are conditioned on the application project, so
    /// referenced libraries build unchanged.
    /// </summary>
    private static async Task<(string Project, string[] Arguments)> WriteBindingsProject(
        BindingsProject app,
        string platform,
        string tfm,
        string? applePlugin,
        NativeRequirements requirements,
        string target
    )
    {
        var output = Path.Combine(
            Root,
            "artifacts/bindings-integration/projects",
            platform,
            app.Name
        );
        Directory.CreateDirectory(output);
        var isApp = $"'$(MSBuildProjectFullPath)' == '{app.Project}'";

        // Imported right after Directory.Build.props (CustomAfterDirectoryBuildProps):
        // output redirection for every project, defaults for the application.
        var props = new XElement(
            "Project",
            new XElement(
                "PropertyGroup",
                new XElement(
                    "DotNativeBindingsBuildDirectory",
                    BindingsBuildDirectory.Resolve(Root, app.Directory, platform, app.Name)
                )
            ),
            new XElement(
                "Import",
                new XAttribute("Project", Path.Combine(Root, "eng/DotNative.Bindings.props"))
            ),
            new XElement(
                "PropertyGroup",
                new XAttribute("Condition", isApp),
                new XElement("OutputType", "Exe"),
                new XElement("PublishAot", "true"),
                // Android resources come from Platform/Android (Gradle host); an app
                // folder named Resources/ must not become AndroidResource items.
                new XElement("EnableDefaultAndroidItems", "false"),
                new XElement(
                    "PublishAotUsingRuntimePack",
                    platform == "android" ? "true" : "false"
                ),
                new XElement("DotNativeAppDirectory", app.Directory),
                new XElement("DotNativeStartupType", app.Startup),
                new XElement("DotNativeCoreCli", typeof(Preview).Assembly.Location),
                new XElement("ApplicationId", app.ApplicationId),
                new XElement(
                    "ApplicationTitle",
                    new XAttribute("Condition", "'$(ApplicationTitle)' == ''"),
                    app.Name
                )
            )
        );

        // Imported at the end of Microsoft.Common targets (CustomAfterMicrosoftCommonTargets).
        // Properties here follow the project body, so they win over app defaults
        // (for example multi-targeting), and are not
        // global properties, which restore would apply to every library.
        var targets = new XElement(
            "Project",
            new XElement(
                "PropertyGroup",
                new XAttribute("Condition", isApp),
                // Restore reads TargetFrameworks; a multi-targeted app must restore
                // only the selected platform framework.
                new XElement("TargetFrameworks", tfm),
                new XElement("PublishAot", "true")
            ),
            new XElement(
                "ItemGroup",
                new XAttribute("Condition", isApp),
                await BuildApplicationCores(app.Project, platform, output, target, managed: false),
                // The DotNative.App package is the non-bindings host; bindings
                // builds link the repository runtime directly.
                new XElement("PackageReference", new XAttribute("Remove", "DotNative.App")),
                // Libraries build for their own framework, not as AOT executables.
                new XElement(
                    "ProjectReference",
                    new XAttribute("Update", "@(ProjectReference)"),
                    new XAttribute(
                        "GlobalPropertiesToRemove",
                        "%(GlobalPropertiesToRemove);RuntimeIdentifier;PublishAot;PublishAotUsingRuntimePack;NativeLib;OutputType"
                    )
                )
            ),
            new XElement(
                "Import",
                new XAttribute("Project", Path.Combine(Root, "eng/DotNative.Bindings.targets")),
                // Repository samples already import it from Samples/Directory.Build.targets.
                new XAttribute(
                    "Condition",
                    isApp + " and '$(DotNativeBindingsTargetsImported)' != 'true'"
                )
            )
        );
        if (platform == "ios" && requirements.PartialPlist(output) is { } usage)
            targets.Add(
                new XElement(
                    "ItemGroup",
                    new XAttribute("Condition", isApp),
                    new XElement("PartialAppManifest", new XAttribute("Include", usage))
                )
            );
        if (applePlugin is not null)
            targets.Add(
                new XElement(
                    "Import",
                    new XAttribute(
                        "Project",
                        Path.Combine(
                            Path.GetDirectoryName(applePlugin)!,
                            "apple-dependencies.targets"
                        )
                    ),
                    new XAttribute("Condition", isApp)
                ),
                new XElement(
                    "ItemGroup",
                    new XAttribute("Condition", isApp),
                    new XElement("NativeLibrary", new XAttribute("Include", applePlugin)),
                    new XElement("LinkerArgument", new XAttribute("Include", "-L/usr/lib/swift"))
                )
            );
        // Restore evaluates a multi-targeted app without TargetFramework (the
        // cross-targeting path), so the framework list is narrowed there too.
        var crossTargeting = new XElement(
            "Project",
            new XElement(
                "PropertyGroup",
                new XAttribute("Condition", isApp),
                new XElement("TargetFrameworks", tfm)
            )
        );
        var crossTargetingPath = Path.Combine(
            output,
            "DotNative.Bindings.App.CrossTargeting.targets"
        );
        // Generated imports are MSBuild inputs. Rewriting unchanged XML
        // invalidates incremental compilation even when the app is untouched.
        WriteIfChanged(crossTargetingPath, crossTargeting.ToString());
        var propsPath = Path.Combine(output, "DotNative.Bindings.App.props");
        var targetsPath = Path.Combine(output, "DotNative.Bindings.App.targets");
        WriteIfChanged(propsPath, props.ToString());
        WriteIfChanged(targetsPath, targets.ToString());
        return (
            app.Project,
            [
                $"-p:TargetFramework={tfm}",
                $"-p:DotNativeBindingsApp={app.Project}",
                $"-p:CustomAfterDirectoryBuildProps={propsPath}",
                $"-p:CustomAfterMicrosoftCommonTargets={targetsPath}",
                $"-p:CustomAfterMicrosoftCommonCrossTargetingTargets={crossTargetingPath}",
            ]
        );
    }
}
