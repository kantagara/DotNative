using System.Diagnostics;
using System.Xml.Linq;

var repo = new DirectoryInfo(Environment.CurrentDirectory);
while (!File.Exists(Path.Combine(repo.FullName, "templates/DotNative.App/AppName.csproj")))
    repo =
        repo.Parent ?? throw new InvalidOperationException("Run inside the DotNative repository.");

VerifySharedAndroidRunner(repo);

// Samples may declare plugin dependencies without changing template scaffolding.
// Each permitted addition is explicit: a changed or missing reference still fails.
var pickerReference = new XElement(
    "ProjectReference",
    new XAttribute("Include", "../../plugins/DotNative.FilePicker/DotNative.FilePicker.csproj"),
    new XAttribute(
        "GlobalPropertiesToRemove",
        "RuntimeIdentifier;PublishAot;PublishAotUsingRuntimePack;NativeLib"
    )
);
var pickerImport = new XElement(
    "Import",
    new XAttribute(
        "Project",
        "../../plugins/DotNative.FilePicker/buildTransitive/DotNative.FilePicker.targets"
    )
);
var bindingsImport = new XElement(
    "Import",
    new XAttribute("Project", "../../eng/DotNative.Bindings.Sample.props"),
    new XAttribute("Condition", "'$(DotNativeBindingsPlatform)' != ''")
);

foreach (
    var (name, bundle, additions) in new (string, string, XElement[])[]
    {
        ("WidgetSamples", "com.dotnative.widgetsamples", [pickerReference, pickerImport]),
        ("Counter", "com.dotnative.counter", [bindingsImport]),
    }
)
{
    var temporary = Directory.CreateTempSubdirectory("dotnative-template-check-");
    try
    {
        var generated = Path.Combine(temporary.FullName, name);
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = repo.FullName };
        foreach (
            var argument in new[]
            {
                "new",
                "dotnative",
                "-n",
                name,
                "-o",
                generated,
                "--bundleId",
                bundle,
            }
        )
            start.ArgumentList.Add(argument);
        if (Environment.GetEnvironmentVariable("DOTNATIVE_TEMPLATE_HIVE") is { Length: > 0 } hive)
        {
            start.ArgumentList.Add("--debug:custom-hive");
            start.ArgumentList.Add(hive);
        }
        using var process = Process.Start(start)!;
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
            throw new Exception("dotnet new failed.");

        var app = File.ReadAllText(Path.Combine(generated, "App.cs"));
        if (
            File.Exists(Path.Combine(generated, "Program.cs"))
            || !app.Contains("public static void Main()")
            || !app.Contains("builder.Build().Run<App>()")
        )
            throw new Exception("The starter must launch from App.cs alone.");

        var sample = Path.Combine(repo.FullName, "Samples", name);
        foreach (var file in Directory.EnumerateFiles(generated, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(generated, file);
            var actual = Path.Combine(sample, relative);
            if (relative == name + ".csproj")
            {
                var expected = XElement.Load(file);
                // Repository samples intentionally exercise the legacy Program.Main default.
                var startup = expected.Descendants("DotNativeStartupType").Single();
                if (startup.Value != name + ".App")
                    throw new Exception("The starter must select its App type.");
                startup.Remove();
                var project = XElement.Load(actual);
                VerifyProject(project, expected, additions);
                // Guard the verifier itself: accepting plugin references must
                // not accidentally accept a changed target framework.
                var changed = new XElement(project);
                changed.Descendants("TargetFramework").Single().Value = "net0.0";
                MustReject(() => VerifyProject(changed, expected, additions));
                foreach (var addition in additions)
                {
                    var missing = new XElement(project);
                    missing
                        .Descendants(addition.Name)
                        .Single(n => XNode.DeepEquals(n, addition))
                        .Remove();
                    MustReject(() => VerifyProject(missing, expected, additions));
                }
            }
            else if (
                relative == ".gitignore"
                || relative.StartsWith("Platform" + Path.DirectorySeparatorChar)
            )
            {
                // Repository samples reuse the template's scene adapter rather than
                // maintaining another copy. Only its import path differs.
                var sceneHeader = Path.Combine("Platform", "iOS", "Runner", "SceneLifecycle.h");
                if (relative == sceneHeader)
                    actual = Path.Combine(repo.FullName, "templates", "DotNative.App", sceneHeader);
                var actualBytes = File.ReadAllBytes(actual);
                if (relative == Path.Combine("Platform", "iOS", "Runner", "main.m"))
                    actualBytes = System.Text.Encoding.UTF8.GetBytes(
                        File.ReadAllText(actual)
                            .Replace(
                                "../../../../../templates/DotNative.App/Platform/iOS/Runner/SceneLifecycle.h",
                                "SceneLifecycle.h",
                                StringComparison.Ordinal
                            )
                    );
                if (!actualBytes.AsSpan().SequenceEqual(File.ReadAllBytes(file)))
                    throw new InvalidDataException($"{name}/{relative} differs from template.");
            }
        }
        Console.WriteLine(
            $"PASS {name}: project scaffolding, declared plugins and native runners match."
        );
    }
    finally
    {
        temporary.Delete(recursive: true);
    }
}

static void VerifyProject(XElement actual, XElement expected, XElement[] additions)
{
    var normalized = new XElement(actual);
    foreach (var addition in additions)
    {
        var matches = normalized
            .Descendants(addition.Name)
            .Where(n => XNode.DeepEquals(n, addition))
            .ToArray();
        if (matches.Length != 1)
            throw new InvalidDataException($"Missing or changed sample dependency: {addition}");
        matches[0].Remove();
    }
    if (!XNode.DeepEquals(normalized, expected))
        throw new InvalidDataException("Sample project scaffolding differs from template.");
}

// The template's Java runtime is the single source of truth for every Android
// runner in the repository (samples and tests included). App-specific behaviour is
// configured through AndroidManifest meta-data, never by editing a copy. This check
// needs no `dotnet new` and catches copies outside the generated-template samples.
static void VerifySharedAndroidRunner(DirectoryInfo repo)
{
    const string template =
        "templates/DotNative.App/Platform/Android/app/src/main/java/com/dotnative/runtime";
    var expected = ReadRuntime(repo, template);
    var copies = TrackedFiles(repo, ":(glob)**/runtime/NativeHost.java")
        .Select(path => Path.GetDirectoryName(path)!.Replace('\\', '/'))
        .Where(path => path != template)
        .ToArray();
    if (copies.Length == 0)
        throw new InvalidDataException(
            "No Android runner copies found; drift check is not scanning the repository."
        );
    var drifted = copies.SelectMany(copy => Drift(copy, ReadRuntime(repo, copy))).ToArray();
    if (drifted.Length > 0)
        throw new InvalidDataException(
            $"Android runners differ from {template}; copy the template over: "
                + string.Join(", ", drifted)
        );
    Console.WriteLine(
        $"PASS Android runner: {copies.Length} copies of {expected.Count} Java files match the template."
    );

    IEnumerable<string> Drift(string copy, Dictionary<string, byte[]> actual) =>
        expected
            .Keys.Union(actual.Keys)
            .Where(name =>
                !expected.TryGetValue(name, out var wanted)
                || !actual.TryGetValue(name, out var found)
                || !found.AsSpan().SequenceEqual(wanted)
            )
            .Select(name => $"{copy}/{name}");
}

static Dictionary<string, byte[]> ReadRuntime(DirectoryInfo repo, string path) =>
    Directory
        .EnumerateFiles(Path.Combine(repo.FullName, path), "*.java")
        .ToDictionary(file => Path.GetFileName(file), File.ReadAllBytes);

// Use the index only for discovery. Read working files so unstaged drift still
// fails, while generated caches, artifacts and local comparisons stay out.
static string[] TrackedFiles(DirectoryInfo repo, string pattern)
{
    var start = new ProcessStartInfo("git")
    {
        WorkingDirectory = repo.FullName,
        RedirectStandardOutput = true,
        ArgumentList = { "ls-files", "-z", "--", pattern },
    };
    using var git = Process.Start(start)!;
    var paths = git.StandardOutput.ReadToEnd();
    git.WaitForExit();
    if (git.ExitCode != 0)
        throw new InvalidOperationException("git ls-files failed while locating Android runners.");
    return paths.Split('\0', StringSplitOptions.RemoveEmptyEntries);
}

static void MustReject(Action check)
{
    try
    {
        check();
    }
    catch (InvalidDataException)
    {
        return;
    }
    throw new Exception("Scaffolding verifier accepted an invalid project.");
}
