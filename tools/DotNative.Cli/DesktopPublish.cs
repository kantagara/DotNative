using System.Formats.Tar;
using System.IO.Compression;
using System.Xml.Linq;

internal static partial class Preview
{
    /// <summary>Result of a desktop build: the runnable folder and its executable.</summary>
    private sealed record DesktopBuild(string Folder, string Executable, string? Archive);

    private static async Task<int> PublishDesktop(DesktopPublishRequest request)
    {
        if (request.Platform == "mac")
            return await PublishMac(request);
        if (
            request.Package
            && request.Platform == "linux"
            && SystemProbe.Shared.Which("appimagetool") is null
        )
            throw new NotSupportedException("Install appimagetool on PATH to build --appimage.");
        var build = await BuildDesktop(request);
        if (request.Package)
        {
            Console.WriteLine($"Distribution file: {build.Archive}");
            Console.WriteLine(
                request.Platform == "windows"
                    ? "The .NET launcher extracts the bundled application to the user cache on first launch."
                    : "Requires GTK 4.8+ and compatible system libraries."
            );
            return 0;
        }
        Console.WriteLine();
        Console.WriteLine($"Published {Path.GetFileName(build.Executable)}: {build.Folder}");
        if (build.Archive is not null)
            Console.WriteLine($"Archive: {build.Archive}");
        Console.WriteLine(
            request.Platform == "windows"
                ? "Runs on Windows 10 1809 or later without installing .NET, the Windows App SDK or the Visual C++ runtime. Ship the whole folder."
                : "Needs GTK 4.8 or later (and libicu unless InvariantGlobalization is true) on the target machine, and a glibc at least as new as this build machine's. Ship the whole folder."
        );
        return 0;
    }

    /// <summary>
    /// Builds a self-contained application folder: the managed application
    /// (NativeAOT by default) owns the process and loads the Rust core, built
    /// with <c>desktop,managed-host</c>, from its own directory. No dev host,
    /// socket or token is involved.
    /// </summary>
    private static async Task<DesktopBuild> BuildDesktop(DesktopPublishRequest request)
    {
        var platform = request.Platform;
        if (
            (platform == "windows" && !OperatingSystem.IsWindows())
            || (platform == "linux" && !OperatingSystem.IsLinux())
        )
            throw new NotSupportedException(
                $"Build {platform} applications on {(platform == "windows" ? "Windows" : "Linux")}: NativeAOT and the native toolkit do not cross-compile between operating systems."
            );
        var target = DesktopPublishTarget.Resolve(
            platform,
            request.Architecture ?? DesktopPublishTarget.HostArchitecture()
        );
        var dotnet = request.Dotnet is null ? "dotnet" : Path.GetFullPath(request.Dotnet);
        var app = ReadBindingsProject(
            request.Project
                ?? (
                    Directory.GetFiles(Environment.CurrentDirectory, "*.csproj").Length == 1
                        ? Environment.CurrentDirectory
                        : Path.Combine(Root, "Samples/Counter")
                )
        );
        var (renderer, runtime) = await ResolveBindingsOptions(
            app.Project,
            dotnet,
            request.Renderer,
            request.Runtime
        );
        SelectRenderer(renderer, platform);
        if (renderer != ApplicationRenderer.Native)
            throw new NotSupportedException(
                "Windows and Linux applications use the native renderer (WinUI 3 / GTK 4)."
            );
        var flavor = runtime == ApplicationRuntime.NativeAot ? "nativeaot" : "managed";
        var work = Path.Combine(
            Root,
            "artifacts/desktop-publish",
            platform,
            app.Name,
            target.Architecture,
            flavor
        );
        Directory.CreateDirectory(work);
        using var lease = AcquireLease($"publish-{platform}-{app.Name}-{target.Architecture}");
        Console.WriteLine(
            $"Desktop application: {app.Name} ({target.RuntimeIdentifier}, {(runtime == ApplicationRuntime.NativeAot ? "NativeAOT" : "managed .NET runtime")}, in-process)."
        );

        // Plugin projects multi-target mobile frameworks; restore only the desktop slice.
        await Exec(
            dotnet,
            [
                "restore",
                app.Project,
                $"-p:DotNativeBindingsPlatform={platform}",
                // Without it the samples' bindings targets assume Counter and
                // add its probe plugin to every application.
                $"-p:DotNativeStartupType={app.Startup}",
            ],
            app.Directory
        );
        var plugins = await DiscoverPlugins(app.Project);
        // The Windows core links the static C runtime so the folder needs no
        // Visual C++ redistributable; its plugins must match.
        var archive = await BuildDesktopPlugins(
            plugins,
            work,
            platform,
            staticRuntime: platform == "windows"
        );

        var packagedCore = await Renderer(target.RustTarget, target.CoreLibrary, archive, dotnet);
        string coreDirectory;
        if (packagedCore is not null)
            coreDirectory = Path.GetDirectoryName(packagedCore)!;
        else
        {
            if (platform == "linux")
                await Exec("pkg-config", ["--atleast-version=4.8", "gtk4"]);
            var cargoOutput = Path.Combine(work, "cargo");
            var cargoEnvironment = new Dictionary<string, string>
            {
                ["DOTNATIVE_PLUGIN_ARCHIVE"] = archive ?? "",
            };
            if (platform == "windows")
                cargoEnvironment[
                    "CARGO_TARGET_"
                        + target.RustTarget.ToUpperInvariant().Replace('-', '_')
                        + "_RUSTFLAGS"
                ] = "-C target-feature=+crt-static";
            await Exec(
                "cargo",
                [
                    "build",
                    "--release",
                    "--locked",
                    "--lib",
                    "--manifest-path",
                    Path.Combine(Root, "native/core/Cargo.toml"),
                    "--features",
                    "desktop,managed-host",
                    "--target",
                    target.RustTarget,
                    "--target-dir",
                    cargoOutput,
                ],
                env: cargoEnvironment
            );
            coreDirectory = Path.Combine(cargoOutput, target.RustTarget, "release");
        }

        string? winui = null;
        if (platform == "windows")
        {
            winui = Path.Combine(work, "winui");
            await BuildWinUIRenderer(dotnet, target.RuntimeIdentifier, winui);
        }

        var managed = Path.Combine(work, "managed");
        if (Directory.Exists(managed))
            Directory.Delete(managed, recursive: true);
        var (project, arguments) = WriteDesktopProject(app, target, runtime);
        await Exec(
            dotnet,
            [
                "publish",
                project,
                "-c",
                "Release",
                "-r",
                target.RuntimeIdentifier,
                "-p:DotNativeDevelopment=true",
                $"-p:DotNativeBindingsPlatform={platform}",
                .. arguments,
                "-o",
                managed,
            ],
            app.Directory
        );

        var output = Path.GetFullPath(
            request.Output
                ?? Path.Combine(app.Directory, "artifacts", "publish", target.RuntimeIdentifier)
        );
        var folder = Path.Combine(output, app.Name);
        var symbols = Path.Combine(output, "symbols");
        foreach (var directory in new[] { folder, symbols })
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
            Directory.CreateDirectory(directory);
        }
        StageDesktopFiles(managed, folder, symbols);
        if (winui is not null)
            StageDesktopFiles(winui, folder, symbols);
        File.Copy(
            Path.Combine(coreDirectory, target.CoreLibrary),
            Path.Combine(folder, target.CoreLibrary),
            overwrite: true
        );
        foreach (var symbol in new[] { "core.pdb", "libcore.so.dwp" })
            if (File.Exists(Path.Combine(coreDirectory, symbol)))
                File.Copy(
                    Path.Combine(coreDirectory, symbol),
                    Path.Combine(symbols, symbol),
                    overwrite: true
                );
        if (platform == "linux")
            await StripLinuxLibrary(Path.Combine(folder, target.CoreLibrary), symbols);

        var executable = Path.Combine(folder, app.Name + target.ExecutableSuffix);
        if (!File.Exists(executable))
            throw new FileNotFoundException(
                "The managed publish did not produce the application executable.",
                executable
            );
        string? packed = null;
        if (request.Package)
            packed = await PackageDesktop(target, dotnet, folder, executable);
        else if (request.Archive)
        {
            packed = Path.Combine(
                output,
                $"{app.Name}-{target.RuntimeIdentifier}"
                    + (platform == "windows" ? ".zip" : ".tar.gz")
            );
            File.Delete(packed);
            if (platform == "windows")
                ZipFile.CreateFromDirectory(
                    folder,
                    packed,
                    CompressionLevel.Optimal,
                    includeBaseDirectory: true
                );
            else
            {
                // Tar keeps the executable bit, which zip tools on Linux often drop.
                await using var file = File.Create(packed);
                await using var gzip = new GZipStream(file, CompressionLevel.Optimal);
                await TarFile.CreateFromDirectoryAsync(folder, gzip, includeBaseDirectory: true);
            }
        }
        return new(folder, executable, packed);
    }

    private static void StageDesktopFiles(string source, string folder, string symbols)
    {
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            if (DesktopPublishTarget.IsBuildByproduct(file))
                continue;
            var destination = Path.Combine(
                DesktopPublishTarget.IsSymbolFile(file) ? symbols : folder,
                Path.GetRelativePath(source, file)
            );
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
        }
    }

    /// <summary>
    /// The release profile keeps line tables in the shared library for crash
    /// symbolication. Ship a stripped copy and keep the unstripped one with the symbols.
    /// </summary>
    private static async Task StripLinuxLibrary(string library, string symbols)
    {
        var probe = await CommandOutput("strip", ["--version"]);
        if (probe.ExitCode != 0)
        {
            Console.WriteLine("strip not found: shipping libcore.so with its debug line tables.");
            return;
        }
        File.Copy(library, Path.Combine(symbols, "libcore.so.debug"), overwrite: true);
        await Exec("strip", ["--strip-unneeded", library]);
    }

    /// <summary>
    /// Builds the application's own project with generated MSBuild hooks, like
    /// the Apple and Android bindings builds (<see cref="WriteBindingsProject"/>),
    /// so its Directory.Build.props chain, analyzers, resources and references apply.
    /// </summary>
    private static (string Project, string[] Arguments) WriteDesktopProject(
        BindingsProject app,
        DesktopPublishTarget target,
        ApplicationRuntime runtime
    )
    {
        var output = Path.Combine(
            Root,
            "artifacts/desktop-publish/projects",
            target.Platform,
            app.Name,
            runtime == ApplicationRuntime.NativeAot ? "nativeaot" : "managed"
        );
        Directory.CreateDirectory(output);
        var isApp = $"'$(MSBuildProjectFullPath)' == '{app.Project}'";
        var aot = runtime == ApplicationRuntime.NativeAot ? "true" : "false";
        XElement[] runtimeProperties =
        [
            new("PublishAot", aot),
            // Mobile projects select the runtime-pack compiler; desktop uses the SDK's ILCompiler.
            new("PublishAotUsingRuntimePack", "false"),
            new("SelfContained", "true"),
            // A managed-runtime application keeps every assembly and reflection-based JSON.
            new("PublishTrimmed", aot),
            new("JsonSerializerIsReflectionEnabledByDefault", aot == "true" ? "false" : "true"),
        ];
        var props = new XElement(
            "Project",
            new XElement(
                "Import",
                new XAttribute("Project", Path.Combine(Root, "eng/DotNative.Bindings.props"))
            ),
            new XElement(
                "PropertyGroup",
                new XAttribute("Condition", isApp),
                new XElement("OutputType", target.Platform == "windows" ? "WinExe" : "Exe"),
                runtimeProperties,
                new XElement("DotNativeAppDirectory", app.Directory),
                new XElement("DotNativeStartupType", app.Startup),
                new XElement("ApplicationId", app.ApplicationId),
                new XElement(
                    "ApplicationTitle",
                    new XAttribute("Condition", "'$(ApplicationTitle)' == ''"),
                    app.Name
                )
            )
        );
        var targets = new XElement(
            "Project",
            new XElement(
                "PropertyGroup",
                new XAttribute("Condition", isApp),
                new XElement("TargetFrameworks", target.TargetFramework),
                runtimeProperties.Select(property => new XElement(property))
            ),
            new XElement(
                "ItemGroup",
                new XAttribute("Condition", isApp),
                CoreProject.CompileItems(app.Project, target.Platform, output, CoreBindings.Generate),
                new XElement("PackageReference", new XAttribute("Remove", "DotNative.App")),
                new XElement("PackageReference", new XAttribute("Remove", "DotNative")),
                new XElement(
                    "ProjectReference",
                    new XAttribute("Update", "@(ProjectReference)"),
                    new XAttribute(
                        "GlobalPropertiesToRemove",
                        "%(GlobalPropertiesToRemove);RuntimeIdentifier;PublishAot;PublishAotUsingRuntimePack;NativeLib;OutputType;SelfContained"
                    )
                )
            ),
            new XElement(
                "Import",
                new XAttribute("Project", Path.Combine(Root, "eng/DotNative.Bindings.targets")),
                new XAttribute(
                    "Condition",
                    isApp + " and '$(DotNativeBindingsTargetsImported)' != 'true'"
                )
            )
        );
        var crossTargeting = new XElement(
            "Project",
            new XElement(
                "PropertyGroup",
                new XAttribute("Condition", isApp),
                new XElement("TargetFrameworks", target.TargetFramework)
            )
        );
        var propsPath = Path.Combine(output, "DotNative.Desktop.App.props");
        var targetsPath = Path.Combine(output, "DotNative.Desktop.App.targets");
        var crossTargetingPath = Path.Combine(
            output,
            "DotNative.Desktop.App.CrossTargeting.targets"
        );
        WriteIfChanged(propsPath, props.ToString());
        WriteIfChanged(targetsPath, targets.ToString());
        WriteIfChanged(crossTargetingPath, crossTargeting.ToString());
        return (
            app.Project,
            [
                $"-p:TargetFramework={target.TargetFramework}",
                $"-p:DotNativeBindingsApp={app.Project}",
                $"-p:CustomAfterDirectoryBuildProps={propsPath}",
                $"-p:CustomAfterMicrosoftCommonTargets={targetsPath}",
                $"-p:CustomAfterMicrosoftCommonCrossTargetingTargets={crossTargetingPath}",
            ]
        );
    }

    /// <summary>
    /// <c>run windows|linux --bindings</c>: the same in-process build as
    /// <c>publish</c>, kept in the SDK work area and launched from there.
    /// </summary>
    private static async Task<int> RunDesktopApplication(
        string platform,
        string? dotnet,
        bool buildOnly,
        BindingsProject app,
        ApplicationRuntime runtime
    )
    {
        var output = Path.Combine(
            Root,
            "artifacts/bindings-integration/desktop",
            platform,
            app.Name,
            runtime == ApplicationRuntime.NativeAot ? "nativeaot" : "managed"
        );
        var build = await BuildDesktop(
            new(
                platform,
                app.Project,
                Runtime: runtime == ApplicationRuntime.NativeAot ? "nativeaot" : "managed",
                Output: output,
                Dotnet: dotnet == "dotnet" ? null : dotnet,
                Archive: false
            )
        );
        Console.WriteLine($"Desktop application: {build.Folder}");
        if (buildOnly)
            return 0;
        await Exec(build.Executable, [], build.Folder);
        return 0;
    }
}
