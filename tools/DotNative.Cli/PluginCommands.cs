internal static partial class Preview
{
    private static async Task<int> RunPluginCommand(CliArguments args)
    {
        string Required(string key) =>
            args.Value(key)
            ?? throw new CliUsageException($"Missing {key} <value>.", args.Command.Name);
        if (args.Command == CliCommands.PluginAdd)
            return await AddPlugin(args);
        if (args.Command == CliCommands.PluginRun)
        {
            var directory = Path.GetFullPath(Required("--project"));
            if (File.Exists(directory))
                directory = Path.GetDirectoryName(directory)!;
            var project = Directory.GetFiles(directory, "*.csproj").Single();
            var example = Path.Combine(directory, "example");
            if (!Directory.Exists(example))
                throw new IOException(
                    "This plugin has no example app. Create it with dotnative plugin new, or add an example directory."
                );
            var managed = System
                .Xml.Linq.XDocument.Load(project)
                .Descendants("DotNativePluginKind")
                .Any(element => element.Value == "Managed");
            var forwarded = new List<string> { "run", args.Positional(0)!, "--project", example };
            foreach (var option in args.Present.Where(o => o != "--project"))
            {
                forwarded.Add(option);
                if (args.Value(option) is { } value)
                    forwarded.Add(value);
            }
            var bindings = managed || CliCommands.BindingsOnlyOptions.Any(args.Has);
            forwarded.Add(bindings ? "--bindings" : "--hot-reload");
            return await Run(forwarded.ToArray());
        }
        if (args.Command == CliCommands.PluginNew)
        {
            var kind = (args.Value("--kind") ?? "native").ToLowerInvariant();
            var project = PluginScaffold.Create(
                Required("--output"),
                Required("--name"),
                kind == "managed",
                Path.Combine(Root, "src/DotNative/DotNative.csproj"),
                Path.Combine(Root, "templates/DotNative.App")
            );
            Console.WriteLine($"Created {kind} plugin: {project}");
            Console.WriteLine(
                $"Example: dotnative plugin run ios --project \"{Path.GetDirectoryName(project)}\""
            );
            if (kind == "managed")
                Console.WriteLine(
                    "C# Android SDK bindings with NativeAOT are experimental (DNPLUGIN001). Use a platform-targeted bindings host; remote mobile preview cannot execute native C# bindings."
                );
            return 0;
        }
        var path = Path.GetFullPath(Required("--project"));
        if (Directory.Exists(path))
            path = Directory.GetFiles(path, "*.csproj").Single();
        var platform = Required("--platform").ToLowerInvariant();
        if (args.Command == CliCommands.PluginPlan)
        {
            await Capture("dotnet", ["restore", path, "--verbosity", "quiet"]);
            var graph = await DiscoverPlugins(path, mobileTarget: platform);
            var plan = graph.Plan(Path.GetDirectoryName(path)!, platform);
            Console.WriteLine(plan.Describe());
            return 0;
        }
        if (
            (platform == "mac" && !OperatingSystem.IsMacOS())
            || (platform == "windows" && !OperatingSystem.IsWindows())
            || (platform == "linux" && !OperatingSystem.IsLinux())
        )
            throw new NotSupportedException("Build this plugin on its target OS.");
        var plugins = await DiscoverPlugins(path);
        if (
            platform == "mac"
            && !plugins.Any(p =>
                p.Entry.Length != 0
                && Directory.Exists(Path.Combine(p.Directory, "Platform/Mac"))
                && Directory
                    .GetFiles(
                        Path.Combine(p.Directory, "Platform/Mac"),
                        "*.swift",
                        SearchOption.AllDirectories
                    )
                    .Any(f => !f.EndsWith(".g.swift", StringComparison.Ordinal))
            )
        )
            throw new InvalidOperationException(
                "No native plugin implementation found for this platform."
            );
        var output = Path.Combine(Path.GetDirectoryName(path)!, "obj", "DotNativePlugin", platform);
        Directory.CreateDirectory(output);
        var result =
            platform == "mac"
                ? await BuildApplePlugins(plugins, output, false, "mac")
                : await BuildDesktopPlugins(plugins, output, platform);
        if (result is null)
            throw new InvalidOperationException(
                "No native plugin implementation found for this platform."
            );
        Console.WriteLine($"Native plugin link input: {result}");
        return 0;
    }
}
