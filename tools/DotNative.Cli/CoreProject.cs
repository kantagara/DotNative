using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

/// <summary>Discover public ABI headers without requiring project file edits.</summary>
internal static class CoreProject
{
    private sealed record Registration(
        string Header,
        string? Namespace = null,
        string? Class = null,
        string? Platform = null
    );

    private sealed record Binding(
        string Header,
        string Library,
        string Namespace,
        string Class,
        string? Platform
    );

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.General)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true,
    };

    private static string ProjectPath(string? path)
    {
        var project = Path.GetFullPath(path ?? ".");
        if (Directory.Exists(project))
        {
            var files = Directory.GetFiles(project, "*.csproj");
            if (files.Length != 1)
                throw new CliUsageException("Choose a single .csproj with --project.");
            project = files[0];
        }
        if (
            !File.Exists(project)
            || !project.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
        )
            throw new CliUsageException($"Expected a .csproj at '{project}'.");
        return project;
    }

    private static string Folder(string project) =>
        Path.Combine(Path.GetDirectoryName(project)!, "Cores");

    private static string DefaultNamespace(string project)
    {
        var xml = XDocument.Load(project);
        return xml.Descendants("RootNamespace").FirstOrDefault()?.Value
            ?? Path.GetFileNameWithoutExtension(project);
    }

    private static Binding Resolve(string project, string library, Registration entry)
    {
        if (!Regex.IsMatch(library, @"\A[A-Za-z_][A-Za-z0-9_-]*\z"))
            throw new InvalidOperationException(
                $"Invalid core name '{library}'. Use --library with a simple name."
            );
        if (string.IsNullOrWhiteSpace(entry.Header))
            throw new InvalidOperationException($"Missing header for '{library}'.");
        if (entry.Platform != null && !Platforms.Contains(entry.Platform))
            throw new InvalidOperationException($"Unknown core platform '{entry.Platform}'.");
        var name = string.Concat(
            library
                .Split(['-', '_'], StringSplitOptions.RemoveEmptyEntries)
                .Select(part => char.ToUpperInvariant(part[0]) + part[1..])
        );
        return new(
            Path.GetFullPath(entry.Header, Folder(project)),
            library,
            entry.Namespace ?? DefaultNamespace(project),
            entry.Class ?? name + "Native",
            entry.Platform
        );
    }

    private static IEnumerable<Binding> Discover(string project)
    {
        var folder = Folder(project);
        if (!Directory.Exists(folder))
            yield break;
        var libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.GetFiles(folder).Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(file);
            string library;
            Registration entry;
            if (name.EndsWith(".h", StringComparison.Ordinal))
            {
                library = Path.GetFileNameWithoutExtension(name);
                entry = new(name);
            }
            else if (name.EndsWith(".core.json", StringComparison.Ordinal))
            {
                library = name[..^".core.json".Length];
                try
                {
                    entry =
                        JsonSerializer.Deserialize<Registration>(File.ReadAllText(file), Json)
                        ?? throw new JsonException("Empty registration.");
                }
                catch (JsonException e)
                {
                    throw new InvalidOperationException(
                        $"Invalid registration '{file}': {e.Message}",
                        e
                    );
                }
            }
            else
                continue;
            if (!libraries.Add(library))
                throw new InvalidOperationException($"Duplicate core '{library}' in '{folder}'.");
            yield return Resolve(project, library, entry);
        }
    }

    internal static readonly string[] Platforms = ["mac", "ios", "android", "windows", "linux"];

    internal static int Run(
        CliArguments args,
        TextWriter output,
        Func<string, string, string, string, string> generate
    )
    {
        var project = ProjectPath(args.Value("--project"));
        var bindings = Discover(project).ToArray();
        if (args.Command == CliCommands.CoreList)
        {
            foreach (var b in bindings)
                output.WriteLine(
                    $"{b.Library}  {b.Namespace}.{b.Class}  {b.Platform ?? "all"}  {Path.GetRelativePath(Path.GetDirectoryName(project)!, b.Header)}"
                );
            if (bindings.Length == 0)
                output.WriteLine(
                    "No cores. Put a header in Cores/ or run dotnative core add <header>."
                );
            return 0;
        }

        string header = Path.GetFullPath(args.Positional(0)!);
        var library = args.Value("--library") ?? Path.GetFileNameWithoutExtension(header);
        var folder = Folder(project);
        var entry = new Registration(
            Path.GetRelativePath(folder, header).Replace(Path.DirectorySeparatorChar, '/'),
            args.Value("--namespace"),
            args.Value("--class"),
            args.Value("--platform")
        );
        var binding = Resolve(project, library, entry);
        if (!File.Exists(header))
            throw new CliUsageException($"Header not found at '{header}'.");
        // Validate the C and the managed names before creating any project files.
        _ = generate(header, library, binding.Namespace, binding.Class);
        if (bindings.Contains(binding))
        {
            output.WriteLine($"Already registered {library}.");
            return 0;
        }
        if (
            bindings.Any(b =>
                b.Library.Equals(library, StringComparison.OrdinalIgnoreCase)
                || SameClass(b, binding)
            )
        )
            throw new InvalidOperationException(
                $"A core already uses '{library}' or '{binding.Namespace}.{binding.Class}'."
            );
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, library + ".core.json");
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        JsonSerializer.Serialize(file, entry, Json);
        file.WriteByte((byte)'\n');
        output.WriteLine($"Added {library} as {binding.Namespace}.{binding.Class} in '{path}'.");
        return 0;
    }

    private static bool SameClass(Binding a, Binding b) =>
        a.Namespace.Equals(b.Namespace, StringComparison.OrdinalIgnoreCase)
        && a.Class.Equals(b.Class, StringComparison.OrdinalIgnoreCase);

    internal static IEnumerable<XElement> CompileItems(
        string project,
        string platform,
        string output,
        Func<string, string, string, string, string> generate,
        Action<string, string>? register = null,
        Func<string, string>? resolveImport = null
    )
    {
        var resolved = new List<Binding>();
        foreach (var binding in Discover(project))
        {
            if (
                binding.Platform != null
                && binding.Platform != (platform == "macos" ? "mac" : platform)
            )
                continue;
            if (resolved.Any(b => SameClass(b, binding)))
                throw new InvalidOperationException(
                    $"Duplicate core class '{binding.Namespace}.{binding.Class}'."
                );
            resolved.Add(binding);
            var source = generate(
                binding.Header,
                resolveImport?.Invoke(binding.Library) ?? binding.Library,
                binding.Namespace,
                binding.Class
            );
            register?.Invoke(binding.Header, binding.Library);
            var path = Path.Combine(
                output,
                "Interop",
                binding.Namespace + "." + binding.Class + ".g.cs"
            );
            CoreCommand.Write(path, source, false, TextWriter.Null, TextWriter.Null);
            yield return new XElement("Compile", new XAttribute("Include", path));
        }
    }
}
