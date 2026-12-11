using System.Runtime.InteropServices;
using System.Xml.Linq;

internal static partial class Preview
{
    // Opt-in platform SDK bindings; Android NativeAOT remains experimental.
    private static async Task<int> RunBindingsDemo(BindingsRequest request)
    {
        var platform = request.Platform == "mac" ? "macos" : request.Platform;
        string? device = request.Device;
        string? projectPath = request.Project;
        string? runtimeOption = request.Runtime;
        string? rendererOption = request.Renderer;
        string? team = request.Team ?? Environment.GetEnvironmentVariable("DOTNATIVE_APPLE_TEAM");
        var sdkRoot = Path.Combine(Root, "artifacts/bindings-integration/dotnet");
        var dotnet =
            request.Dotnet is not null ? Path.GetFullPath(request.Dotnet)
            : File.Exists(Path.Combine(sdkRoot, "dotnet")) ? Path.Combine(sdkRoot, "dotnet")
            : "dotnet";
        bool buildOnly = request.BuildOnly;
        string? publishProfilePath = request.PublishProfile;
        string? applicationId = request.ApplicationId;
        var publishProfile = publishProfilePath is null
            ? null
            : MobilePublishProfile.Load(publishProfilePath, platform);
        if (publishProfile is not null && device is not null)
            throw new ArgumentException(
                "Release publishing does not accept a device; use run without a publish profile for device testing."
            );
        if (publishProfile is not null && !buildOnly)
            throw new ArgumentException(
                "Use publish or --build-only with --publish-profile; release packages are not installed automatically."
            );
        var appProject = ReadBindingsProject(projectPath ?? Path.Combine(Root, "Samples/Counter"));
        if (applicationId is not null)
        {
            if (
                !System.Text.RegularExpressions.Regex.IsMatch(
                    applicationId,
                    @"^[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z][A-Za-z0-9_]*)+$"
                )
            )
                throw new ArgumentException("Invalid --application-id.");
            appProject = appProject with { ApplicationId = applicationId };
        }
        var renderer = await ResolveRenderer(appProject.Project, dotnet, rendererOption);
        SelectRenderer(renderer, platform);
        var runtime = await ResolveRuntime(appProject.Project, dotnet, runtimeOption);
        if (publishProfile is not null && runtime != ApplicationRuntime.Managed)
            throw new ArgumentException("Mobile publishing currently requires --runtime managed.");
        if (renderer == ApplicationRenderer.Skia && runtime != ApplicationRuntime.Managed)
            throw new NotSupportedException(
                "Mobile Skia currently requires --runtime managed; NativeAOT packaging is not enabled."
            );
        if (
            platform is not ("ios" or "macos")
            && (request.Xcode is not null || request.StrictXcode)
        )
            throw new CliUsageException(
                "--xcode and --strict-xcode apply to ios and mac builds only.",
                "run"
            );
        if (request.Release && (platform != "android" || runtime != ApplicationRuntime.NativeAot))
            throw new CliUsageException(
                "--release selects the Gradle release variant of Android NativeAOT builds; other bindings builds are already Release.",
                "run"
            );
        if (platform is "windows" or "linux")
            return await RunDesktopBindingsDemo(platform, dotnet, buildOnly, appProject, runtime);
        // Resolve Xcode/workload compatibility before any native compilation starts.
        var appleToolchain = await PrepareAppleToolchain(
            platform,
            runtime == ApplicationRuntime.Managed
                ? ManagedTargetFramework(platform)
                : $"net10.0-{platform}",
            dotnet,
            appProject.Project,
            request.Xcode,
            request.StrictXcode,
            release: publishProfile is not null
        );
        if (runtime == ApplicationRuntime.Managed)
            return await RunManagedBindings(
                platform,
                dotnet,
                buildOnly,
                appProject,
                device,
                team,
                renderer,
                publishProfile,
                appleToolchain?.MSBuildArguments ?? []
            );
        if (request.Team is not null)
            throw new ArgumentException(
                "--team is currently supported by managed iOS device builds only."
            );
        using var lease = AcquireLease("bindings-" + platform);
        if (
            !OperatingSystem.IsMacOS()
            || RuntimeInformation.ProcessArchitecture != Architecture.Arm64
        )
            throw new NotSupportedException(
                "This mobile/Apple integration proof currently requires an Apple Silicon Mac."
            );
        if (platform == "ios" && !buildOnly && device is null)
            throw new ArgumentException(
                "Select an iOS simulator with --device <UDID>; use dotnative devices to list them."
            );

        Console.WriteLine(
            "Experimental SDK-bindings integration. Android NativeAOT and the iOS simulator build override are not production support guarantees."
        );
        var rid = platform switch
        {
            "ios" => "iossimulator-arm64",
            "android" => "android-arm64",
            _ => "osx-arm64",
        };
        var rust = platform switch
        {
            "ios" => "aarch64-apple-ios-sim",
            "android" => "aarch64-linux-android",
            _ => "aarch64-apple-darwin",
        };
        if (platform == "android")
            await Exec("bash", ["eng/build-core.sh", "linux-bionic-arm64"]);
        else
            await Exec(
                "cargo",
                [
                    "build",
                    "--release",
                    "--locked",
                    "--manifest-path",
                    "native/core/Cargo.toml",
                    "--target",
                    rust,
                ]
            );

        var tfm = platform == "android" ? "net10.0-android" : $"net10.0-{platform}";
        var pluginOutput = Path.Combine(
            Root,
            "artifacts/bindings-integration/plugins",
            platform,
            appProject.Name
        );
        Directory.CreateDirectory(pluginOutput);
        var plugins = await DiscoverPlugins(appProject.Project);
        var applePlugin =
            platform == "android"
                ? null
                : await BuildApplePlugins(
                    plugins,
                    pluginOutput,
                    false,
                    platform == "macos" ? "mac" : "ios"
                );
        var (bindingsProject, bindingsArguments) = WriteBindingsProject(
            appProject,
            platform,
            tfm,
            applePlugin
        );
        var build = new List<string>
        {
            platform == "macos" ? "publish" : "build",
            bindingsProject,
            "-c",
            "Release",
            $"-p:DotNativeBindingsPlatform={platform}",
            $"-p:RuntimeIdentifier={rid}",
        };
        build.AddRange(bindingsArguments);
        if (platform == "ios")
            build.Add("-p:_IsPublishing=true");
        if (platform != "android")
            build.Add("-p:EnableCodeSigning=false");
        build.AddRange(appleToolchain?.MSBuildArguments ?? []);
        if (platform == "android")
        {
            var androidSdk =
                Environment.GetEnvironmentVariable("ANDROID_HOME")
                ?? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Library/Android/sdk"
                );
            build.Add($"-p:AndroidSdkDirectory={androidSdk}");
            if (Environment.GetEnvironmentVariable("JAVA_HOME") is { Length: > 0 } java)
                build.Add($"-p:JavaSdkDirectory={java}");
        }
        await Exec(dotnet, build.ToArray());
        var output = Path.Combine(
            Root,
            "artifacts/bindings-integration/build",
            platform,
            appProject.Name + "/bin/Release",
            tfm,
            rid
        );
        if (platform == "android")
        {
            // Use the Java support assets of the SDK that built the app (NativeAOT
            // pipeline). Historical mono.* class names do not imply a Mono VM.
            if (dotnet == "dotnet")
                throw new ArgumentException(
                    "Android staging requires --dotnet with the full SDK executable path."
                );
            sdkRoot = Path.GetDirectoryName(dotnet)!;
            var stage = Path.Combine(
                Root,
                "artifacts/bindings-integration/android-stage",
                appProject.Name
            );
            if (Directory.Exists(stage))
                Directory.Delete(stage, recursive: true);
            Directory.CreateDirectory(Path.Combine(stage, "jniLibs/arm64-v8a"));
            File.Copy(
                Path.Combine(output, "native/" + appProject.Name + ".so"),
                Path.Combine(stage, "jniLibs/arm64-v8a/lib" + appProject.Name + ".so")
            );
            var generated = Path.Combine(
                Root,
                "artifacts/bindings-integration/build/android/" + appProject.Name + "/obj/Release",
                tfm,
                rid,
                "android/src"
            );
            if (
                !File.Exists(
                    Path.Combine(generated, "net/dot/jni/nativeaot/NativeAotRuntimeProvider.java")
                )
            )
                throw new InvalidOperationException(
                    "The Android SDK did not retain its NativeAOT bootstrap source. Refusing to package an app that would crash at launch."
                );
            CopyTree(generated, Path.Combine(stage, "java"));
            foreach (
                var resource in Directory.EnumerateFiles(
                    Path.Combine(stage, "java"),
                    "R.java",
                    SearchOption.AllDirectories
                )
            )
                File.Delete(resource);
            // Exported by eng/DotNative.Bindings.targets from the SDK that built the app.
            var sdkJars = Path.Combine(output, "dotnative-android-sdk");
            // The SDK regenerates some Mono.Android callable wrappers for NativeAOT
            // (registered through net.dot.jni.ManagedPeer). The prebuilt jar still carries
            // the Mono flavour of the same classes: drop those, or the generated source
            // and the jar define a class twice (a dex merge error in release variants).
            CopyJarWithoutClasses(
                Path.Combine(sdkJars, "mono.android.jar"),
                Path.Combine(stage, "mono.android.jar"),
                Directory
                    .EnumerateFiles(
                        Path.Combine(stage, "java"),
                        "*.java",
                        SearchOption.AllDirectories
                    )
                    .Select(file =>
                        Path.ChangeExtension(
                                Path.GetRelativePath(Path.Combine(stage, "java"), file),
                                null
                            )
                            .Replace(Path.DirectorySeparatorChar, '/')
                    )
                    .ToHashSet(StringComparer.Ordinal)
            );
            var runtimeJar =
                Directory.GetFiles(sdkJars, "java_runtime*.jar").SingleOrDefault()
                ?? throw new InvalidOperationException(
                    "The Android build did not export its Java runtime jar."
                );
            File.Copy(runtimeJar, Path.Combine(stage, "java_runtime_net6.jar"));
            var javaAssets = Path.Combine(output, "dotnative-java");
            if (Directory.Exists(javaAssets))
                foreach (var jar in Directory.GetFiles(javaAssets, "*.jar"))
                    File.Copy(jar, Path.Combine(stage, Path.GetFileName(jar)), overwrite: true);
            var runner = Path.Combine(pluginOutput, "Android");
            CopyTree(Path.Combine(appProject.Directory, "Platform/Android"), runner);
            // Resources marked DotNativeAsset ship as APK assets (see DotNative.AppAssets);
            // Gradle compresses what is worth it and stores images as they are.
            var assets = Path.Combine(output, "dotnative-assets");
            var packagedAssets = Path.Combine(runner, "app/src/main/assets");
            // Drop assets of an earlier build unless the app's own runner project has some.
            if (
                Directory.Exists(packagedAssets)
                && !Directory.Exists(
                    Path.Combine(appProject.Directory, "Platform/Android/app/src/main/assets")
                )
            )
                Directory.Delete(packagedAssets, recursive: true);
            if (Directory.Exists(assets))
                CopyTree(assets, packagedAssets);
            StageAndroidPlugins(
                plugins,
                runner,
                Path.Combine(appProject.Directory, "Platform/Android/app/build.gradle")
            );
            var gradle = Path.Combine(runner, "app/build.gradle");
            File.WriteAllText(
                gradle,
                System.Text.RegularExpressions.Regex.Replace(
                    File.ReadAllText(gradle),
                    "applicationId '[^']+'",
                    $"applicationId '{appProject.ApplicationId}'"
                )
            );
            var manifest = XDocument.Load(Path.Combine(runner, "app/src/main/AndroidManifest.xml"));
            XNamespace android = "http://schemas.android.com/apk/res/android";
            manifest
                .Root!.Element("application")!
                .Add(
                    new XElement(
                        "provider",
                        new XAttribute(
                            android + "name",
                            "net.dot.jni.nativeaot.NativeAotRuntimeProvider"
                        ),
                        new XAttribute(
                            android + "authorities",
                            appProject.ApplicationId + ".bindings-init"
                        ),
                        new XAttribute(android + "exported", "false"),
                        new XAttribute(android + "initOrder", "1999999999")
                    )
                );
            manifest.Save(Path.Combine(stage, "AndroidManifest.xml"));
            var gradleArguments = new List<string>
            {
                "./gradlew",
                "--console=plain",
                request.Release ? "assembleRelease" : "assembleDebug",
                $"-PdotNativeBindingsDir={stage}",
                $"-PdotNativeLibraryName={appProject.Name}",
            };
            if (request.Release)
            {
                // Optimized, non-debuggable variant for local measurement and device
                // testing. It is signed with the debug key unless the app's Gradle
                // project configures release signing; it is not a store package.
                // R8 shrinks the Java side (AndroidX, Material, Kotlin) and unused resources.
                var rules = Path.Combine(stage, "release-keep.pro");
                File.WriteAllText(
                    rules,
                    ReleaseKeepRules(
                        [
                            Path.Combine(stage, "java"),
                            Path.Combine(runner, "app/src/main/java"),
                            Path.Combine(runner, "app/src/main/kotlin"),
                            Path.Combine(runner, "obj/DotNative/native/plugin-java"),
                        ],
                        Directory.GetFiles(stage, "*.jar")
                    )
                );
                var signing = Path.Combine(stage, "release-signing.init.gradle");
                File.WriteAllText(
                    signing,
                    $$"""
                    allprojects {
                        afterEvaluate { project ->
                            if (project.plugins.hasPlugin('com.android.application')) {
                                def release = project.android.buildTypes.release
                                if (release.signingConfig == null)
                                    release.signingConfig = project.android.signingConfigs.debug
                                release.minifyEnabled = true
                                release.shrinkResources = true
                                release.proguardFiles(
                                    project.android.getDefaultProguardFile('proguard-android-optimize.txt'),
                                    '{{rules.Replace("\\", "/")}}'
                                )
                            }
                        }
                    }

                    """
                );
                gradleArguments.Add("-I");
                gradleArguments.Add(signing);
            }
            await Exec("bash", gradleArguments.ToArray(), runner);
            var apk = Path.Combine(
                runner,
                request.Release
                    ? "app/build/outputs/apk/release/app-release.apk"
                    : "app/build/outputs/apk/debug/app-debug.apk"
            );
            Console.WriteLine($"NativeAOT + Rust APK: {apk}");
            if (buildOnly)
                return 0;
            var androidSdk =
                Environment.GetEnvironmentVariable("ANDROID_HOME")
                ?? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Library/Android/sdk"
                );
            var adb = Path.Combine(androidSdk, "platform-tools/adb");
            string[] selector = device is null ? [] : ["-s", device];
            await Exec(adb, [.. selector, "install", "-r", apk]);
            await Exec(adb, [.. selector, "shell", "am", "force-stop", appProject.ApplicationId]);
            await Exec(
                adb,
                [
                    .. selector,
                    "shell",
                    "am",
                    "start",
                    "-n",
                    appProject.ApplicationId + "/com.dotnative.runtime.NativeHost",
                ]
            );
            return 0;
        }

        var app = Path.Combine(output, appProject.Name + ".app");
        // SDK-produced helper dylibs must be signed individually for local runs.
        foreach (
            var library in Directory.EnumerateFiles(app, "*.dylib", SearchOption.AllDirectories)
        )
            await Exec("codesign", ["--force", "--sign", "-", library]);
        await Exec("codesign", ["--force", "--sign", "-", app]);
        Console.WriteLine($"NativeAOT + Rust bundle: {app}");
        if (buildOnly)
            return 0;
        if (platform == "ios")
        {
            await Exec("xcrun", ["simctl", "bootstatus", device!, "-b"]);
            await Exec("xcrun", ["simctl", "install", device!, app]);
            await Exec(
                "xcrun",
                [
                    "simctl",
                    "launch",
                    "--terminate-running-process",
                    "--console-pty",
                    device!,
                    appProject.ApplicationId,
                ]
            );
        }
        else
            await Exec(Path.Combine(app, "Contents/MacOS", appProject.Name), []);
        return 0;
    }

    // The Rust core, NativeAOT code and plugins reach Java by name through JNI, which R8
    // cannot see. Everything that is host, plugin or .NET runtime Java is kept whole; what
    // remains to shrink is what those classes pull from Maven (AndroidX, Material, Kotlin).
    private static string ReleaseKeepRules(
        IEnumerable<string> sourceRoots,
        IEnumerable<string> jars
    )
    {
        var packages = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var root in sourceRoots.Where(Directory.Exists))
        foreach (
            var file in Directory
                .EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Where(file => Path.GetExtension(file) is ".java" or ".kt")
        )
            packages.Add(
                Path.GetRelativePath(root, Path.GetDirectoryName(file)!)
                    .Replace(Path.DirectorySeparatorChar, '.')
            );
        foreach (var jar in jars)
        {
            using var archive = System.IO.Compression.ZipFile.OpenRead(jar);
            foreach (var entry in archive.Entries)
                if (
                    entry.FullName.EndsWith(".class", StringComparison.Ordinal)
                    && entry.FullName.LastIndexOf('/') is > 0 and var slash
                )
                    packages.Add(entry.FullName[..slash].Replace('/', '.'));
        }
        packages.Remove(".");
        return string.Join(
                '\n',
                packages
                    .Select(package => $"-keep class {package}.* {{ *; }}")
                    .Append(
                        "-keepclasseswithmembernames,includedescriptorclasses class * { native <methods>; }"
                    )
                    // Generated only for the Mono runtime; NativeAOT never loads it.
                    .Append("-dontwarn mono.MonoPackageManager_Resources")
            ) + "\n";
    }

    private static void CopyJarWithoutClasses(
        string source,
        string destination,
        IReadOnlySet<string> classes
    )
    {
        using var input = System.IO.Compression.ZipFile.OpenRead(source);
        using var output = System.IO.Compression.ZipFile.Open(
            destination,
            System.IO.Compression.ZipArchiveMode.Create
        );
        foreach (var entry in input.Entries)
        {
            var name = entry.FullName;
            if (name.EndsWith(".class", StringComparison.Ordinal))
            {
                // Nested and anonymous classes (Outer$Inner) belong to the outer source file.
                var type = name[..^6];
                var nested = type.IndexOf('$', type.LastIndexOf('/') + 1);
                if (classes.Contains(nested < 0 ? type : type[..nested]))
                    continue;
            }
            var copy = output.CreateEntry(name, System.IO.Compression.CompressionLevel.Optimal);
            copy.LastWriteTime = entry.LastWriteTime;
            using var from = entry.Open();
            using var to = copy.Open();
            from.CopyTo(to);
        }
    }

    private static async Task<int> RunDesktopBindingsDemo(
        string platform,
        string dotnet,
        bool buildOnly,
        BindingsProject appProject,
        ApplicationRuntime runtime
    )
    {
        if (
            (platform == "windows" && !OperatingSystem.IsWindows())
            || (platform == "linux" && !OperatingSystem.IsLinux())
        )
            throw new NotSupportedException("Run the desktop bindings demo on its target OS.");
        var arch = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.Arm64 => "arm64",
            Architecture.X64 => "x64",
            _ => throw new NotSupportedException("Use ARM64 or x64."),
        };
        var rid = $"{(platform == "windows" ? "win" : "linux")}-{arch}";
        var rust =
            $"{(arch == "arm64" ? "aarch64" : "x86_64")}-{(platform == "windows" ? "pc-windows-msvc" : "unknown-linux-gnu")}";
        var output = Path.Combine(
            Root,
            "artifacts/bindings-integration/desktop",
            platform,
            appProject.Name,
            runtime == ApplicationRuntime.NativeAot ? "nativeaot" : "managed"
        );
        using var lease = AcquireLease(platform);
        if (!buildOnly)
            EnsurePortFree(platform == "windows" ? 4974 : 4975);
        Console.WriteLine(
            $"Desktop host: {runtime}, self-contained deployment + separate native renderer."
        );
        Directory.CreateDirectory(output);
        var plugins = await DiscoverPlugins(appProject.Project);
        var references = WritePreviewPluginReferences(plugins, output, appProject.Project);
        await Exec(
            dotnet,
            [
                "publish",
                "tools/DotNative.DevHost",
                "-c",
                "Release",
                "-r",
                rid,
                $"-p:PublishAot={runtime == ApplicationRuntime.NativeAot}",
                $"-p:PublishTrimmed={runtime == ApplicationRuntime.NativeAot}",
                "-p:SelfContained=true",
                "-p:UseAppHost=true",
                $"-p:JsonSerializerIsReflectionEnabledByDefault={runtime == ApplicationRuntime.Managed}",
                $"-p:DotNativeBindingsPlatform={platform}",
                $"-p:DotNativeApp={appProject.Directory}",
                $"-p:DotNativeStartupType={appProject.Startup}",
                $"-p:DotNativePlatform={platform.ToUpperInvariant()}",
                $"-p:DotNativePreviewPlugins={references}",
                $"-p:DirectoryBuildPropsPath={Path.Combine(Root, "eng/DotNative.Bindings.props")}",
                "-o",
                Path.Combine(output, "managed"),
            ]
        );
        var archive = await BuildDesktopPlugins(plugins, output, platform);
        await Exec(
            "cargo",
            [
                "build",
                "--release",
                "--locked",
                "--manifest-path",
                "native/core/Cargo.toml",
                "--features",
                "desktop,dev-host",
                "--bin",
                "dotnative-desktop",
                "--target",
                rust,
            ],
            env: new() { ["DOTNATIVE_PLUGIN_ARCHIVE"] = archive ?? "" }
        );
        var suffix = platform == "windows" ? ".exe" : "";
        var renderer = Path.Combine(output, appProject.Name + suffix);
        File.Copy(
            Path.Combine(Root, "native/core/target", rust, "release", "dotnative-desktop" + suffix),
            renderer,
            true
        );
        if (platform == "windows")
            await BuildWinUIRenderer(dotnet, rid, output);
        if (buildOnly)
        {
            Console.WriteLine($"Desktop proof: {output}");
            return 0;
        }
        // Keep the host lifecycle explicit on both platforms; the Windows runner
        // auto-starts its adjacent managed host, while Linux needs it started here.
        if (platform == "windows")
        {
            await Exec(renderer, []);
            return 0;
        }
        var ready = Path.Combine(output, "host.ready");
        File.Delete(ready);
        var token = PreviewSecret.NewToken();
        using var host = Start(
            Path.Combine(output, "managed/DotNative.DevHost"),
            ["Linux", "--once"],
            Root,
            new() { ["DotNativePreviewReadyFile"] = ready, [PreviewSecret.TokenVariable] = token }
        );
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Stopping.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            while (!File.Exists(ready))
            {
                if (host.HasExited)
                    throw new InvalidOperationException("Bindings host exited before startup.");
                await Task.Delay(100, timeout.Token);
            }
            await Exec(renderer, [], env: new() { [PreviewSecret.TokenVariable] = token });
        }
        finally
        {
            await StopOwnedProcess(host);
        }
        return 0;
    }
}
