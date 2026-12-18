using System.Text.Json;
using System.Xml.Linq;

internal static partial class Preview
{
    // Use DotNative.App's static archives, like the template's AppKit runner.
    // The macOS bindings host builds a bundle and may rely on companion dylibs.
    private static async Task<int> PublishMac(DesktopPublishRequest request)
    {
        if (
            !OperatingSystem.IsMacOS()
            || DesktopPublishTarget.HostArchitecture() != "arm64"
            || (
                request.Architecture is not null
                && !request.Architecture.Equals("arm64", StringComparison.OrdinalIgnoreCase)
            )
        )
            throw new NotSupportedException(
                "publish mac requires an Apple Silicon Mac and --arch arm64."
            );
        var app = ReadBindingsProject(request.Project ?? Environment.CurrentDirectory);
        var runner = Path.Combine(app.Directory, "Platform/Mac/Runner/main.m");
        if (!File.Exists(runner))
            throw new FileNotFoundException($"Missing AppKit runner: {runner}");
        var dotnet = request.Dotnet is null ? "dotnet" : Path.GetFullPath(request.Dotnet);
        var (renderer, runtime) = await ResolveBindingsOptions(
            app.Project,
            dotnet,
            request.Renderer,
            request.Runtime
        );
        RendererSelection.RequireApplicationHost(renderer, "mac");
        if (runtime != ApplicationRuntime.NativeAot)
            throw new NotSupportedException(
                "publish mac requires --runtime nativeaot for a single executable."
            );
        var output = Path.GetFullPath(
            request.Output ?? Path.Combine(app.Directory, "artifacts/publish/osx-arm64")
        );
        var destination = Path.Combine(output, app.Name + (request.Bundle ? ".app" : ""));
        var icon = request.Icon is null
            ? Path.Combine(app.Directory, "Platform/Mac/AppIcon.icns")
            : Path.GetFullPath(request.Icon);
        if (request.Icon is null && !File.Exists(icon))
            icon = Path.ChangeExtension(icon, ".png");
        if (request.Icon is not null && !File.Exists(icon))
            throw new FileNotFoundException("Icon not found: " + icon);
        using var lease = AcquireLease($"publish-mac-{app.Name}-arm64");
        Directory.CreateDirectory(output);
        var work = Path.Combine(
            app.Directory,
            "obj/DotNative",
            "publish-mac-" + Guid.NewGuid().ToString("N")
        );
        var stage = Path.Combine(output, $".dotnative-{Guid.NewGuid():N}");
        var artifact = Path.Combine(stage, Path.GetFileName(destination));
        var staged = request.Bundle ? Path.Combine(artifact, "Contents/MacOS", app.Name) : artifact;
        Directory.CreateDirectory(work);
        var installed = false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(staged)!);
            await Exec(
                dotnet,
                [
                    "publish",
                    app.Project,
                    "-c",
                    "Release",
                    "-r",
                    "osx-arm64",
                    "-o",
                    work,
                    "-p:DotNativeRenderer=native",
                    "-p:DotNativeRuntime=nativeaot",
                ],
                app.Directory
            );
            var archive = Path.Combine(work, app.Name + ".a");
            if (!File.Exists(archive))
                throw new InvalidOperationException(
                    "Expected a DotNative.App NativeAOT archive at " + archive
                );
            using var plan = JsonDocument.Parse(
                File.ReadAllText(Path.Combine(work, "apple-dependencies.json"))
            );
            if (plan.RootElement.GetProperty("bundleInputs").GetArrayLength() != 0)
                throw new NotSupportedException(
                    "This plugin requires an app bundle. Single-file publishing cannot ship external frameworks or resources."
                );
            await Exec(
                "xcrun",
                [
                    "clang",
                    "-fobjc-arc",
                    "-arch",
                    "arm64",
                    "-mmacosx-version-min=13.0",
                    runner,
                    "-Xlinker",
                    "-force_load",
                    "-Xlinker",
                    archive,
                    .. Directory
                        .GetFiles(Path.Combine(work, "link-inputs"))
                        .Order(StringComparer.Ordinal),
                    "-framework",
                    "AppKit",
                    "-framework",
                    "QuartzCore",
                    "-framework",
                    "CoreText",
                    "-framework",
                    "WebKit",
                    "-framework",
                    "CoreGraphics",
                    "-framework",
                    "Foundation",
                    "-framework",
                    "Security",
                    "-framework",
                    "GSS",
                    "-licucore",
                    "-lc++",
                    "@" + Path.Combine(work, "plugins.link.rsp"),
                    "-o",
                    staged,
                ]
            );
            var libraries = await Capture("xcrun", ["otool", "-L", staged]);
            foreach (
                var line in libraries.Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1)
            )
            {
                var library = line.TrimStart();
                if (
                    !library.StartsWith("/System/Library/", StringComparison.Ordinal)
                    && !library.StartsWith("/usr/lib/", StringComparison.Ordinal)
                )
                    throw new NotSupportedException(
                        $"Cannot publish a single file with external dependency: {library}"
                    );
            }
            await Exec(
                "codesign",
                ["--force", "--sign", "-", "--identifier", app.ApplicationId, staged]
            );
            await Exec("codesign", ["--verify", "--strict", staged]);
            if (request.Bundle)
            {
                await WriteMacBundle(app, artifact, File.Exists(icon) ? icon : null);
                await Exec("codesign", ["--force", "--sign", "-", artifact]);
                await Exec("codesign", ["--verify", "--strict", "--deep", artifact]);
                if (Directory.Exists(destination))
                {
                    if (
                        new DirectoryInfo(destination).LinkTarget != null
                        || !File.Exists(
                            Path.Combine(destination, "Contents/Resources/.dotnative-published")
                        )
                    )
                        throw new IOException(
                            $"Refusing to replace an unmanaged bundle at {destination}."
                        );
                    var backup = Path.Combine(stage, "previous.app");
                    Directory.Move(destination, backup);
                    try
                    {
                        Directory.Move(artifact, destination);
                    }
                    catch
                    {
                        Directory.Move(backup, destination);
                        throw;
                    }
                }
                else
                    Directory.Move(artifact, destination);
            }
            else
                File.Move(staged, destination, overwrite: true);
            installed = true;
            Console.WriteLine($"Published macOS arm64 (ad-hoc signed): {destination}");
            return 0;
        }
        finally
        {
            if (
                Directory.Exists(stage)
                && (installed || !Directory.Exists(Path.Combine(stage, "previous.app")))
            )
                Directory.Delete(stage, true);
            Directory.Delete(work, recursive: true);
        }
    }

    private static async Task WriteMacBundle(BindingsProject app, string bundle, string? icon)
    {
        var contents = Path.Combine(bundle, "Contents");
        var resources = Directory.CreateDirectory(Path.Combine(contents, "Resources")).FullName;
        File.WriteAllText(Path.Combine(resources, ".dotnative-published"), app.Name);
        var plist = Path.Combine(contents, "Info.plist");
        WritePlist(
            plist,
            app.Name,
            app.ApplicationId,
            false,
            Path.Combine(app.Directory, "Platform/Mac/Info.plist")
        );
        var document = XDocument.Load(plist);
        var properties = document.Root!.Element("dict")!;
        void Add(string key, string value)
        {
            var existing = properties.Elements("key").FirstOrDefault(e => e.Value == key);
            if (existing is null)
                properties.Add(new XElement("key", key), new XElement("string", value));
            else
                existing.ElementsAfterSelf().First().ReplaceWith(new XElement("string", value));
        }
        Add("CFBundleName", app.Name);
        var project = XDocument.Load(app.Project);
        string Read(string name, string fallback) =>
            project.Descendants(name).FirstOrDefault()?.Value ?? fallback;
        Add("CFBundleDisplayName", Read("ApplicationTitle", app.Name));
        Add("CFBundleShortVersionString", Read("ApplicationDisplayVersion", "1.0"));
        Add("CFBundleVersion", Read("ApplicationVersion", "1"));

        if (icon != null)
        {
            var target = Path.Combine(resources, "AppIcon.icns");
            if (Path.GetExtension(icon).Equals(".icns", StringComparison.OrdinalIgnoreCase))
                File.Copy(icon, target);
            else if (Path.GetExtension(icon).Equals(".png", StringComparison.OrdinalIgnoreCase))
            {
                var set = Directory
                    .CreateDirectory(
                        Path.Combine(Path.GetDirectoryName(bundle)!, "AppIcon.iconset")
                    )
                    .FullName;
                foreach (var size in new[] { 16, 32, 128, 256, 512 })
                foreach (var scale in new[] { 1, 2 })
                {
                    var pixels = (size * scale).ToString();
                    var file = $"icon_{size}x{size}{(scale == 2 ? "@2x" : "")}.png";
                    await Exec(
                        "sips",
                        ["-z", pixels, pixels, icon, "--out", Path.Combine(set, file)]
                    );
                }
                await Exec("iconutil", ["-c", "icns", set, "-o", target]);
            }
            else
                throw new ArgumentException("Expected an .icns or .png icon.");
            Add("CFBundleIconFile", "AppIcon.icns");
        }
        document.Save(plist);
    }
}
