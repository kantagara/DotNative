using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DotNative.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

/// <summary>
/// 'dotnative plugin generate': builds the contract model of a plugin project with the same parser
/// the source generator uses, runs the registered native emitters, and writes the generated files
/// and dotnative/contracts.lock (or, with --check, reports what would change).
/// </summary>
internal static class ContractGenerate
{
    private const string LockPath = ContractLock.RelativePath;

    /// <summary>Returns 0 on success, 1 on contract errors or (with check) stale files.</summary>
    internal static int Run(string? project, bool check, TextWriter output, TextWriter error)
    {
        try
        {
            var directory = ResolveDirectory(project);
            return Generate(directory, check, output, error);
        }
        catch (InvalidOperationException problem)
        {
            error.WriteLine("dotnative: " + problem.Message);
            return 1;
        }
    }

    private static int Generate(string directory, bool check, TextWriter output, TextWriter error)
    {
        var analysis = Analyze(directory);
        if (analysis.HasErrors)
        {
            foreach (var diagnostic in analysis.Diagnostics)
                error.WriteLine(ContractDiagnostics.Format(diagnostic));
            error.WriteLine(
                $"dotnative: {analysis.Diagnostics.Count} contract error(s); nothing was {(check ? "checked" : "written")}."
            );
            return 1;
        }
        if (analysis.Set.Contracts.Count == 0)
        {
            output.WriteLine(
                $"No [NativeChannel] or [NativeCallback] contracts found in {directory}."
            );
            return 0;
        }

        var files = Emit(directory, analysis.Set);
        var lockText = ContractLock
            .Create(
                analysis.Set,
                files.Select(f => new LockFile(
                    f.RelativePath,
                    ContractCanonical.Sha256Hex(f.Content)
                ))
            )
            .ToText();
        var expected = files.Append(new GeneratedFile(LockPath, lockText)).ToList();

        // Validate all destinations before changing any file, including the previous lock.
        foreach (var file in expected)
            Absolute(directory, file.RelativePath);
        var previousLock = Read(Absolute(directory, LockPath));
        var obsolete = new List<LockFile>();
        if (previousLock is not null)
        {
            var current = expected.Select(f => f.RelativePath).ToHashSet(StringComparer.Ordinal);
            foreach (var old in ContractLock.Parse(previousLock).Files)
            {
                if (current.Contains(old.Path))
                    continue;
                if (
                    !old.Path.StartsWith("Platform/", StringComparison.Ordinal)
                    || !Path.GetFileName(old.Path).Contains(".g.", StringComparison.Ordinal)
                )
                    throw new InvalidOperationException($"Unsafe obsolete output path: {old.Path}");
                VerifiedObsoletePath(directory, old);
                obsolete.Add(old);
            }
        }

        if (check)
        {
            var problems = new List<string>();
            foreach (var file in expected)
            {
                var existing = Read(Absolute(directory, file.RelativePath));
                if (existing is null)
                    problems.Add($"  missing  {file.RelativePath}");
                else if (existing != file.Content)
                    problems.Add(
                        $"  changed  {file.RelativePath}{Describe(file.RelativePath, existing, analysis.Set)}"
                    );
            }
            foreach (var old in obsolete)
                problems.Add($"  obsolete {old.Path} (no longer generated)");
            if (problems.Count == 0)
            {
                output.WriteLine(
                    $"Native contract files are up to date ({analysis.Set.Contracts.Count} contract(s), {files.Count} file(s))."
                );
                return 0;
            }
            error.WriteLine("Native contract files are stale:");
            foreach (var problem in problems)
                error.WriteLine(problem);
            error.WriteLine("Run 'dotnative plugin generate' and commit the result.");
            return 1;
        }

        // Remove verified stale outputs before replacing the lock that records their hashes.
        foreach (var old in obsolete)
        {
            var path = VerifiedObsoletePath(directory, old);
            if (path is null)
                continue;
            File.Delete(path);
            output.WriteLine($"  removed {old.Path} (no longer generated)");
        }
        var written = 0;
        foreach (var file in expected)
        {
            var path = Absolute(directory, file.RelativePath);
            if (Read(path) == file.Content)
                continue;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, new UTF8Encoding(false).GetBytes(file.Content));
            written++;
            output.WriteLine($"  wrote {file.RelativePath}");
        }
        foreach (var contract in analysis.Set.Contracts)
            output.WriteLine($"  {contract.Name} v{contract.Version} {contract.Hash}");
        output.WriteLine(
            $"Generated {analysis.Set.Contracts.Count} contract(s); {written} file(s) written, {expected.Count - written} unchanged."
        );
        if (files.Count == 0)
            output.WriteLine(
                "No native platform directories (for example Platform/Android) exist; only dotnative/contracts.lock was written."
            );
        return 0;
    }

    // Check both during preflight and immediately before deletion. A previously missing
    // file may have appeared, or a user may have edited it while other files were checked.
    private static string? VerifiedObsoletePath(string directory, LockFile old)
    {
        var path = Absolute(directory, old.Path);
        var existing = Read(path);
        if (existing is null)
            return null;
        if (ContractCanonical.Sha256Hex(existing) != old.Sha256)
            throw new InvalidOperationException(
                $"Refusing to delete modified obsolete output {old.Path}. "
                    + $"Its SHA-256 differs from {LockPath}. Review and move or restore it before regenerating."
            );
        return path;
    }

    /// <summary>Builds the compilation of a plugin project's sources and analyses its contracts.</summary>
    internal static AnalysisResult Analyze(string directory)
    {
        var options = new CSharpParseOptions(LanguageVersion.Latest);
        var trees = new List<SyntaxTree>();
        foreach (var path in SourceFiles(directory))
            trees.Add(CSharpSyntaxTree.ParseText(File.ReadAllText(path), options, path));
        if (ImplicitUsingsSource(directory) is { } implicitUsings)
            trees.Add(
                CSharpSyntaxTree.ParseText(implicitUsings, options, "<DotNative>/ImplicitUsings.cs")
            );
        var compilation = CSharpCompilation.Create(
            "PluginContracts",
            trees,
            References.Value,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable
            )
        );
        if (compilation.GetTypeByMetadataName(ContractNames.NativeChannel) is null)
            compilation = compilation.AddSyntaxTrees(
                CSharpSyntaxTree.ParseText(
                    ContractSources.Attributes,
                    options,
                    "<DotNative>/ContractAttributes.cs"
                ),
                CSharpSyntaxTree.ParseText(
                    ContractSources.RuntimeDeclarations,
                    options,
                    "<DotNative>/Section7Declarations.cs"
                )
            );
        return ContractAnalysis.Analyze(compilation);
    }

    private static readonly string[] SdkImplicitUsings =
    [
        "System",
        "System.Collections.Generic",
        "System.IO",
        "System.Linq",
        "System.Net.Http",
        "System.Threading",
        "System.Threading.Tasks",
    ];

    /// <summary>
    /// The global usings MSBuild would generate for the project: the Microsoft.NET.Sdk defaults when
    /// <c>ImplicitUsings</c> is enabled (read from Directory.Build.props files up the tree, then the
    /// .csproj, the last assignment winning) plus the <c>&lt;Using&gt;</c> items of those files.
    /// Null when nothing applies.
    /// </summary>
    internal static string? ImplicitUsingsSource(string directory)
    {
        var files = new List<string>();
        for (
            var dir = new DirectoryInfo(Path.GetFullPath(directory));
            dir is not null;
            dir = dir.Parent
        )
        {
            var props = Path.Combine(dir.FullName, "Directory.Build.props");
            if (
                File.Exists(props)
                && (File.GetAttributes(props) & FileAttributes.ReparsePoint) == 0
            )
                files.Insert(0, props);
        }
        files.AddRange(
            Directory.GetFiles(directory, "*.csproj", SkipLinks).Order(StringComparer.Ordinal)
        );

        var enabled = false;
        var usings = new List<(string Name, string? Alias, bool Static)>();
        foreach (var file in files)
        {
            System.Xml.Linq.XDocument document;
            try
            {
                document = System.Xml.Linq.XDocument.Load(file);
            }
            catch (System.Xml.XmlException)
            {
                continue;
            }
            foreach (var element in document.Descendants())
            {
                switch (element.Name.LocalName)
                {
                    case "ImplicitUsings":
                        var value = element.Value.Trim();
                        if (value.Contains("$("))
                            break;
                        enabled =
                            value.Equals("enable", StringComparison.OrdinalIgnoreCase)
                            || value.Equals("true", StringComparison.OrdinalIgnoreCase);
                        break;
                    case "Using":
                        var include = element.Attribute("Include")?.Value.Trim();
                        var remove = element.Attribute("Remove")?.Value.Trim();
                        if (!string.IsNullOrEmpty(include) && !include.Contains("$("))
                            usings.Add(
                                (
                                    include,
                                    element.Attribute("Alias")?.Value.Trim(),
                                    string.Equals(
                                        element.Attribute("Static")?.Value.Trim(),
                                        "true",
                                        StringComparison.OrdinalIgnoreCase
                                    )
                                )
                            );
                        if (!string.IsNullOrEmpty(remove))
                            usings.RemoveAll(u => u.Name == remove);
                        break;
                }
            }
        }

        var lines = new List<string>();
        if (enabled)
            lines.AddRange(SdkImplicitUsings.Select(name => "global using global::" + name + ";"));
        foreach (var (name, alias, isStatic) in usings.Distinct())
            lines.Add(
                !string.IsNullOrEmpty(alias) ? "global using " + alias + " = global::" + name + ";"
                : isStatic ? "global using static global::" + name + ";"
                : "global using global::" + name + ";"
            );
        return lines.Count == 0 ? null : string.Join("\n", lines) + "\n";
    }

    private static readonly Lazy<IReadOnlyList<MetadataReference>> References = new(() =>
        ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(path =>
            {
                var name = Path.GetFileName(path);
                return name.StartsWith("System.", StringComparison.Ordinal)
                    || name.StartsWith("Microsoft.Win32.", StringComparison.Ordinal)
                    || name
                        is "System.dll"
                            or "mscorlib.dll"
                            or "netstandard.dll"
                            or "Microsoft.CSharp.dll"
                            or "WindowsBase.dll";
            })
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToList()
    );

    // Parse the evaluated Compile list, never load a plugin into the CLI process.
    internal static IEnumerable<NativeDeclaration> ReadDeclarations(
        IEnumerable<string> files,
        IEnumerable<string> defines,
        bool app
    )
    {
        var options = new CSharpParseOptions(LanguageVersion.Latest, preprocessorSymbols: defines);
        var trees = files
            .Distinct()
            .Where(File.Exists)
            .Select(path => CSharpSyntaxTree.ParseText(File.ReadAllText(path), options, path))
            .ToArray();
        if (!trees.Any(tree => tree.GetCompilationUnitRoot().AttributeLists.Count != 0))
            yield break;
        var compilation = CSharpCompilation.Create(
            "NativeDeclarations",
            trees.Append(CSharpSyntaxTree.ParseText(ContractSources.Attributes, options)),
            References.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        foreach (var attr in compilation.Assembly.GetAttributes())
        {
            var location = attr.ApplicationSyntaxReference!.GetSyntax().GetLocation().GetLineSpan();
            var source = $"{location.Path}:{location.StartLinePosition.Line + 1}";
            if (Declaration(attr, source, app) is { } declaration)
                yield return declaration;
        }
    }

    private static readonly Lazy<CSharpCompilation> Runtime = new(() =>
        CSharpCompilation.Create(
            "DotNative",
            [CSharpSyntaxTree.ParseText(ContractSources.Attributes)],
            References.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        )
    );

    internal static IEnumerable<NativeDeclaration> ReadPackageDeclarations(string file)
    {
        var reference = MetadataReference.CreateFromFile(file);
        var compilation = CSharpCompilation.Create(
            "PackageInspection",
            references: References
                .Value.Append(Runtime.Value.ToMetadataReference())
                .Append(reference)
        );
        if (compilation.GetAssemblyOrModuleSymbol(reference) is not IAssemblySymbol assembly)
            throw new InvalidDataException($"DNNATIVE001: Cannot inspect {file}.");
        foreach (var attr in assembly.GetAttributes())
            if (Declaration(attr, file, false) is { } declaration)
                yield return declaration;
    }

    private static NativeDeclaration? Declaration(AttributeData attribute, string source, bool app)
    {
        var type = attribute.AttributeClass?.ToDisplayString();
        var args = attribute.ConstructorArguments;
        const string prefix = "DotNative.";
        if (
            type == "System.Reflection.AssemblyMetadataAttribute"
            && args.Length == 2
            && args[0].Value is string key
            && key.StartsWith(prefix, StringComparison.Ordinal)
        )
        {
            var name = key[prefix.Length..];
            return IsNative(name) ? new(name, args[1].Value as string ?? "", source, app) : null;
        }
        const string ns = "DotNative.Plugins.";
        if (
            type == null
            || !type.StartsWith(ns, StringComparison.Ordinal)
            || !type.EndsWith("Attribute", StringComparison.Ordinal)
        )
            return null;
        var kind = type[ns.Length..^"Attribute".Length];
        if (!IsNative(kind))
            return null;
        static bool IsNative(string name) =>
            name is "AndroidPermission" or "IosPermission" or "IosFramework" or "MavenDependency"
            || name.EndsWith("Usage", StringComparison.Ordinal);
        if (args.Length != 1 || args[0].Value is not string value)
            throw new InvalidDataException(
                $"DNNATIVE001: {source}: {kind} requires a constant string."
            );
        return new(kind, value, source, app);
    }

    private static List<GeneratedFile> Emit(string directory, ContractSet set)
    {
        var hasAndroid = Directory.Exists(Absolute(directory, "Platform/Android"));
        var context = new NativeEmitContext(
            directory,
            hasAndroid ? KotlinPackage(directory) : null,
            relative => Directory.Exists(Absolute(directory, relative)),
            PluginName(directory)
        );
        var files = new Dictionary<string, GeneratedFile>(StringComparer.Ordinal);
        foreach (var emitter in NativeEmitters.All())
        foreach (var file in emitter.Emit(set, context))
        {
            var normalized = file with { Content = file.Content.Replace("\r\n", "\n") };
            if (!files.TryAdd(normalized.RelativePath, normalized))
                throw new InvalidOperationException(
                    $"Emitter '{emitter.Name}' produced '{file.RelativePath}', which another emitter already produced."
                );
        }
        return files.Values.OrderBy(f => f.RelativePath, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// The plugin's name, which generated files are named after (<c>&lt;name&gt;.Contracts.g.swift</c>):
    /// the .csproj file name without extension (the first, in ordinal order, if there are several).
    /// </summary>
    internal static string PluginName(string directory) =>
        Path.GetFileNameWithoutExtension(
            Directory
                .GetFiles(directory, "*.csproj", SkipLinks)
                .Order(StringComparer.Ordinal)
                .First()
        );

    /// <summary>
    /// The Kotlin package of the generated file (design section 10): "kotlinPackage" in
    /// dotnative/plugin.json, else the package of the first .kt file (ordinal path order) in
    /// Platform/Android, else null. Throws <see cref="InvalidOperationException"/> for a malformed
    /// plugin.json or an invalid package name.
    /// </summary>
    internal static string? KotlinPackage(string directory)
    {
        var manifest = Absolute(directory, "dotnative/plugin.json");
        if (File.Exists(manifest))
        {
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(File.ReadAllText(manifest));
            }
            catch (JsonException exception)
            {
                throw new InvalidOperationException(
                    $"dotnative/plugin.json is not valid JSON: {exception.Message}"
                );
            }
            using (document)
                if (
                    document.RootElement.ValueKind == JsonValueKind.Object
                    && document.RootElement.TryGetProperty("kotlinPackage", out var package)
                )
                {
                    var text =
                        package.ValueKind == JsonValueKind.String ? package.GetString() : null;
                    if (text is null || !PackageName.IsMatch(text))
                        throw new InvalidOperationException(
                            "dotnative/plugin.json: \"kotlinPackage\" must be a Kotlin package name such as \"com.example.plugin\"."
                        );
                    return text;
                }
        }
        var android = Absolute(directory, "Platform/Android");
        if (Directory.Exists(android))
            foreach (
                var file in Directory
                    .GetFiles(
                        android,
                        "*.kt",
                        new EnumerationOptions
                        {
                            AttributesToSkip = FileAttributes.ReparsePoint,
                            IgnoreInaccessible = false,
                            RecurseSubdirectories = true,
                        }
                    )
                    .OrderBy(
                        path => Path.GetRelativePath(android, path).Replace('\\', '/'),
                        StringComparer.Ordinal
                    )
            )
                if (
                    Regex.Match(
                        File.ReadAllText(file),
                        @"^\s*package\s+([\w.]+)",
                        RegexOptions.Multiline
                    ) is
                    { Success: true } match
                )
                    return match.Groups[1].Value;
        return null;
    }

    private static readonly Regex PackageName = new(@"^[A-Za-z_]\w*(\.[A-Za-z_]\w*)*$");

    private static string Describe(string relativePath, string existing, ContractSet set)
    {
        if (relativePath != LockPath)
            return "";
        var old = ContractLock.Parse(existing);
        var details = new List<string>();
        foreach (var contract in set.Contracts)
        {
            var entry = old.Contracts.FirstOrDefault(c =>
                c.Name == contract.Name && c.Version == contract.Version
            );
            if (entry is null)
                details.Add($"{contract.Name} v{contract.Version} is new");
            else if (entry.Hash != contract.Hash)
                details.Add(
                    $"{contract.Name} v{contract.Version}: {entry.Hash} -> {contract.Hash}"
                );
        }
        foreach (var entry in old.Contracts)
            if (!set.Contracts.Any(c => c.Name == entry.Name && c.Version == entry.Version))
                details.Add($"{entry.Name} v{entry.Version} was removed");
        return details.Count == 0 ? "" : " (" + string.Join("; ", details) + ")";
    }

    // The selected project is the trust boundary. Inspect each component before descending,
    // including dangling links that File.Exists and Directory.Exists can report as missing.
    private static string Absolute(string directory, string relative)
    {
        var path = directory;
        foreach (var part in relative.Split('/'))
        {
            if (
                part is "" or "." or ".."
                || part.Contains('\\')
                || part.Contains(':')
                || part.Contains('\0')
            )
                throw new InvalidOperationException($"Unsafe generated path: {relative}");
            path = Path.Combine(path, part);
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException(
                        $"Refusing to follow symlink or reparse point in {relative}: {path}"
                    );
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        return path;
    }

    private static readonly EnumerationOptions SkipLinks = new()
    {
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false,
    };

    /// <summary>File text with CRLF folded to LF, so checkouts with autocrlf compare equal.</summary>
    private static string? Read(string path) =>
        File.Exists(path) ? File.ReadAllText(path).Replace("\r\n", "\n") : null;

    internal static string ResolveDirectory(string? project)
    {
        var path = Path.GetFullPath(project ?? Environment.CurrentDirectory);
        if (File.Exists(path))
            path = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(path))
            throw new DirectoryNotFoundException($"Project directory not found: {path}");
        if (Directory.GetFiles(path, "*.csproj", SkipLinks).Length == 0)
        {
            if (Directory.GetFiles(path, "*.csproj").Length != 0)
                throw new InvalidOperationException(
                    $"Refusing to follow a project symlink in {path}."
                );
            throw new FileNotFoundException(
                $"No .csproj found in {path}. Pass --project <plugin directory>."
            );
        }
        return path;
    }

    /// <summary>
    /// The project's *.cs files, skipping bin/obj and nested projects (such as example apps), then
    /// the single-file <c>&lt;Compile Include="..."&gt;</c> links of its .csproj that point outside
    /// the directory, so a project that links a shared contract file is analysed like it is built.
    /// </summary>
    private static IEnumerable<string> SourceFiles(string directory)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in DirectorySourceFiles(directory))
            if (seen.Add(Path.GetFullPath(file)))
                yield return file;
        foreach (var file in LinkedSourceFiles(directory))
            if (seen.Add(Path.GetFullPath(file)))
                yield return file;
    }

    private static IEnumerable<string> LinkedSourceFiles(string directory)
    {
        foreach (
            var project in Directory
                .GetFiles(directory, "*.csproj", SkipLinks)
                .Order(StringComparer.Ordinal)
        )
        {
            System.Xml.Linq.XDocument document;
            try
            {
                document = System.Xml.Linq.XDocument.Load(project);
            }
            catch (System.Xml.XmlException)
            {
                continue;
            }
            foreach (var item in document.Descendants().Where(e => e.Name.LocalName == "Compile"))
            {
                var include = item.Attribute("Include")?.Value;
                if (string.IsNullOrWhiteSpace(include))
                    continue;
                include = include.Replace('\\', '/');
                if (include.Contains('*') || include.Contains("$(") || include.Contains(';'))
                    continue;
                var path = Path.GetFullPath(Path.Combine(directory, include));
                if (!path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                    continue;
                var relative = Path.GetRelativePath(directory, path)
                    .Replace(Path.DirectorySeparatorChar, '/');
                if (
                    !Path.IsPathRooted(relative)
                    && !relative.StartsWith("../", StringComparison.Ordinal)
                )
                    Absolute(directory, relative);
                if (
                    File.Exists(path)
                    && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0
                )
                    yield return path;
            }
        }
    }

    private static IEnumerable<string> DirectorySourceFiles(string directory)
    {
        var pending = new Stack<string>();
        pending.Push(directory);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            foreach (
                var file in Directory
                    .GetFiles(current, "*.cs", SkipLinks)
                    .Order(StringComparer.Ordinal)
            )
                yield return file;
            foreach (
                var child in Directory
                    .GetDirectories(current, "*", SkipLinks)
                    .Order(StringComparer.Ordinal)
                    .Reverse()
            )
            {
                var name = Path.GetFileName(child);
                if (name is "bin" or "obj" or ".git" or "node_modules" || name.StartsWith('.'))
                    continue;
                if (Directory.GetFiles(child, "*.csproj", SkipLinks).Length > 0)
                    continue;
                pending.Push(child);
            }
        }
    }
}
