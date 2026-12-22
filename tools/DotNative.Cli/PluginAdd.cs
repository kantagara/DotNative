using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

internal static partial class Preview
{
    private static async Task<int> AddPlugin(CliArguments args)
    {
        var app = ReadBindingsProject(args.Value("--project") ?? Environment.CurrentDirectory);
        var spec = args.Positional(0)!;
        var doc = XDocument.Load(app.Project, LoadOptions.PreserveWhitespace);
        var root = doc.Root!;
        var originalElementCount = root.Elements().Count();
        string ns;
        string method;
        var dotnet = args.Value("--dotnet") is { } tool ? Path.GetFullPath(tool) : "dotnet";
        var originalProject = File.ReadAllBytes(app.Project);
        if (Directory.Exists(spec) || File.Exists(spec))
        {
            var project = PhysicalProjectPath(
                Directory.Exists(spec) ? Directory.GetFiles(spec, "*.csproj").Single() : spec
            );
            var plugin = XDocument.Load(project);
            if (
                !plugin.Descendants("DotNativePluginKind").Any()
                && !plugin.Descendants("DotNativePluginEntry").Any()
            )
                throw new ArgumentException("Expected a DotNative plugin project.");
            var name = Path.GetFileNameWithoutExtension(project);
            ns = plugin.Descendants("RootNamespace").FirstOrDefault()?.Value ?? name;
            method = "Add" + ns.Replace(".", "");
            if (!args.Has("--registration"))
            {
                var registrations = Directory
                    .EnumerateFiles(Path.GetDirectoryName(project)!, "*.cs")
                    .SelectMany(file =>
                        CSharpSyntaxTree
                            .ParseText(File.ReadAllText(file))
                            .GetRoot()
                            .DescendantNodes()
                            .OfType<MethodDeclarationSyntax>()
                    )
                    .Where(m =>
                        m.Identifier.Text.StartsWith("Add", StringComparison.Ordinal)
                        && m.Modifiers.Any(t => t.Text == "public")
                        && m.Modifiers.Any(t => t.Text == "static")
                        && m.ParameterList.Parameters.Count == 1
                        && m.ParameterList.Parameters[0].Modifiers.Any(t => t.Text == "this")
                        && m.ParameterList.Parameters[0].Type?.ToString().Split('.').Last()
                            == "IServiceCollection"
                    )
                    .ToArray();
                if (registrations.Length != 1)
                    throw new ArgumentException(
                        "Specify --registration Namespace.AddMethod for this plugin."
                    );
                var registrationMethod = registrations[0];
                method = registrationMethod.Identifier.Text;
                ns = string.Join(
                    ".",
                    registrationMethod
                        .Ancestors()
                        .OfType<BaseNamespaceDeclarationSyntax>()
                        .Reverse()
                        .Select(n => n.Name.ToString())
                );
            }
            string Relative(string p) => Path.GetRelativePath(app.Directory, p).Replace('\\', '/');
            if (Path.GetDirectoryName(project) == app.Directory)
                throw new ArgumentException("Keep the plugin in its own directory.");
            var relative = Relative(project);
            if (relative.IndexOfAny(['$', ';', '*', '?', '%']) >= 0)
                throw new ArgumentException("Unsupported MSBuild path.");
            if (
                !root.Descendants("ProjectReference")
                    .Any(e => e.Attribute("Include")?.Value.Replace('\\', '/') == relative)
            )
            {
                var group = new XElement(
                    "ItemGroup",
                    new XElement("ProjectReference", new XAttribute("Include", relative))
                );
                if (
                    !relative.StartsWith("../", StringComparison.Ordinal)
                    && !Path.IsPathRooted(relative)
                )
                    group.Add(
                        new XElement(
                            "Compile",
                            new XAttribute(
                                "Remove",
                                Relative(Path.GetDirectoryName(project)!) + "/**/*.cs"
                            )
                        )
                    );
                root.Add(group);
            }
            var targets = Path.Combine(
                Path.GetDirectoryName(project)!,
                "buildTransitive",
                name + ".targets"
            );
            if (
                File.Exists(targets)
                && !root.Elements("Import")
                    .Any(e => e.Attribute("Project")?.Value == Relative(targets))
            )
                root.Add(
                    new XElement(
                        "Import",
                        new XAttribute("Project", Relative(targets)),
                        new XAttribute(
                            "Condition",
                            "'$(DotNativeBindingsPlatform)' == '' and '$(DotNativePreviewAppProject)' == ''"
                        )
                    )
                );
        }
        else
        {
            var match = Regex.Match(spec, @"^([A-Za-z_][\w.\-]*)@(\d+\.\d+\.\d+(?:-[\w.-]+)?)$");
            if (!match.Success)
                throw new ArgumentException(
                    "Specify an existing plugin project or Package.Id@version."
                );
            ns = match.Groups[1].Value;
            var version = match.Groups[2].Value;
            var existing = root.Descendants("PackageReference")
                .FirstOrDefault(e =>
                    string.Equals(
                        (string?)e.Attribute("Include"),
                        ns,
                        StringComparison.OrdinalIgnoreCase
                    )
                );
            if (existing is null)
                root.Add(
                    new XElement(
                        "ItemGroup",
                        new XElement(
                            "PackageReference",
                            new XAttribute("Include", ns),
                            new XAttribute("Version", version)
                        )
                    )
                );
            else if ((string?)existing.Attribute("Version") != version)
                throw new ArgumentException(
                    "This package already has a different version. Update the project explicitly."
                );
            (ns, method) = await InspectPackage(
                app,
                dotnet,
                ns,
                version,
                existing is null,
                args.Has("--registration")
            );
        }
        if (args.Value("--registration") is { } registration)
        {
            var split = registration.LastIndexOf('.');
            if (split < 1)
                throw new ArgumentException("Expected Namespace.AddMethod.");
            ns = registration[..split];
            method = registration[(split + 1)..];
        }
        if (
            !ns.Split('.').All(SyntaxFacts.IsValidIdentifier)
            || !SyntaxFacts.IsValidIdentifier(method)
        )
            throw new ArgumentException(
                "Invalid registration. Use --registration Namespace.AddMethod."
            );
        var matches = new List<(string File, string Text, string Edited)>();
        foreach (var path in Directory.GetFiles(app.Directory, "*.cs"))
        {
            var text = File.ReadAllText(path);
            var syntax = CSharpSyntaxTree.ParseText(text).GetCompilationUnitRoot();
            foreach (
                var local in syntax.DescendantNodes().OfType<LocalDeclarationStatementSyntax>()
            )
            {
                var variable = local.Declaration.Variables.SingleOrDefault(v =>
                    v.Initializer?.Value is InvocationExpressionSyntax call
                    && call.Expression.ToString()
                        .EndsWith("DotNativeApplication.CreateBuilder", StringComparison.Ordinal)
                );
                if (variable is null || local.Parent is not BlockSyntax block)
                    continue;
                var service = variable.Identifier.Text + ".Services." + method;
                var edited = text;
                if (
                    !block
                        .DescendantNodes()
                        .OfType<InvocationExpressionSyntax>()
                        .Any(i => i.Expression.ToString() == service)
                )
                {
                    var newline = text.Contains("\r\n") ? "\r\n" : "\n";
                    var indent = new string(
                        ' ',
                        local.GetLocation().GetLineSpan().StartLinePosition.Character
                    );
                    edited = text.Insert(local.Span.End, newline + indent + service + "();");
                    if (!syntax.Usings.Any(u => u.Name?.ToString() == ns))
                        edited = edited.Insert(
                            syntax.Usings.LastOrDefault()?.FullSpan.End ?? 0,
                            "using " + ns + ";" + newline
                        );
                }
                matches.Add((path, text, edited));
            }
        }
        if (matches.Count != 1)
            throw new ArgumentException(
                $"Expected one application builder in a top-level .cs file. Register {ns}.{method} manually."
            );
        var change = matches.Single();
        if (
            XNode.DeepEquals(XDocument.Load(app.Project, LoadOptions.PreserveWhitespace), doc)
            && change.Text == change.Edited
        )
        {
            Console.WriteLine("Plugin already registered.");
            return 0;
        }
        var originalSource = File.ReadAllBytes(change.File);
        try
        {
            var added = root.Elements().Skip(originalElementCount).ToArray();
            if (added.Length != 0)
            {
                // Keep the original formatting and comments in the project.
                var projectText = File.ReadAllText(app.Project);
                var end = projectText.LastIndexOf("</Project>", StringComparison.Ordinal);
                if (end < 0)
                    throw new InvalidDataException("Expected an SDK project.");
                var newline = projectText.Contains("\r\n") ? "\r\n" : "\n";
                var lines = added.SelectMany(e =>
                    e.ToString().ReplaceLineEndings("\n").Split('\n')
                );
                var additions = string.Join(newline, lines.Select(line => "  " + line)) + newline;
                File.WriteAllText(app.Project, projectText.Insert(end, additions));
            }
            if (change.Text != change.Edited)
                File.WriteAllText(change.File, change.Edited);
            await Exec(dotnet, ["restore", app.Project], app.Directory);
        }
        catch
        {
            File.WriteAllBytes(app.Project, originalProject);
            File.WriteAllBytes(change.File, originalSource);
            throw;
        }
        Console.WriteLine($"Registered {ns}.{method} in {change.File}.");
        return 0;
    }
}
