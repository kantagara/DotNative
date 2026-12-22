using System.Runtime.InteropServices;

internal static partial class Preview
{
    private static async Task<int> RunManagedBindings(
        string platform,
        string dotnet,
        bool buildOnly,
        BindingsProject app,
        string? device,
        string? team,
        ApplicationRenderer renderer = ApplicationRenderer.Native,
        MobilePublishProfile? publishProfile = null,
        IReadOnlyList<string>? toolchainArguments = null
    )
    {
        if (
            !OperatingSystem.IsMacOS()
            || RuntimeInformation.ProcessArchitecture != Architecture.Arm64
        )
            throw new NotSupportedException(
                "Apple and Android managed builds currently require an Apple Silicon build host."
            );
        var (physicalIos, selectedDevice) = await SelectAppleDevice(
            platform,
            device,
            team,
            buildOnly,
            publishProfile is not null
        );
        device = selectedDevice;
        using var lease = AcquireLease("bindings-" + platform);
        var output = Path.Combine(Root, "artifacts/managed-integration", platform, app.Name);
        Directory.CreateDirectory(output);
        if (renderer == ApplicationRenderer.Skia)
            output = Path.Combine(output, "skia");
        Directory.CreateDirectory(output);
        if (publishProfile is not null)
            output = Path.Combine(output, "release");
        Directory.CreateDirectory(output);
        var cargoOutput = Path.Combine(output, "cargo");
        var target = platform switch
        {
            "ios" => physicalIos ? "aarch64-apple-ios" : "aarch64-apple-ios-sim",
            "android" => "aarch64-linux-android",
            _ => "aarch64-apple-darwin",
        };
        var rid = platform switch
        {
            "ios" => physicalIos ? "ios-arm64" : "iossimulator-arm64",
            "android" => "android-arm64",
            _ => "osx-arm64",
        };
        var environment = new Dictionary<string, string>();
        if (platform == "android")
        {
            var ndk =
                Environment.GetEnvironmentVariable("ANDROID_NDK_HOME")
                ?? Path.Combine(AndroidSdkDirectory(), "ndk/29.0.14206865");
            environment["CARGO_TARGET_AARCH64_LINUX_ANDROID_LINKER"] = Path.Combine(
                ndk,
                "toolchains/llvm/prebuilt/darwin-x86_64/bin/aarch64-linux-android30-clang"
            );
        }
        var plugins = await DiscoverPlugins(
            app.Project,
            refreshAssets: true,
            mobileTarget: platform
        );
        var requirements = plugins.Plan(app.Directory, platform);
        var packagedCore = await Renderer(
            target,
            platform == "android" ? "libcore.so" : "managed-host.a",
            dotnet: dotnet
        );
        if (packagedCore is null)
            await Exec(
                "cargo",
                [
                    "build",
                    "--release",
                    "--locked",
                    "--manifest-path",
                    "native/core/Cargo.toml",
                    "--features",
                    "managed-host",
                    "--target",
                    target,
                    "--target-dir",
                    cargoOutput,
                ],
                env: environment
            );
        string? skiaLibrary = null;
        if (renderer == ApplicationRenderer.Skia)
        {
            skiaLibrary = await Renderer(
                target,
                platform == "android" ? "libdotnative_skia_layout.so" : "skia.a",
                dotnet: dotnet
            );
            if (skiaLibrary is null)
            {
                await Exec(
                    "cargo",
                    [
                        "build",
                        "--release",
                        "--locked",
                        "--manifest-path",
                        "native/skia-layout/Cargo.toml",
                        "--features",
                        "managed-host",
                        "--target",
                        target,
                        "--target-dir",
                        cargoOutput,
                    ],
                    env: environment
                );
                skiaLibrary = Path.Combine(
                    cargoOutput,
                    target,
                    "release",
                    platform == "android"
                        ? "libdotnative_skia_layout.so"
                        : "libdotnative_skia_layout.a"
                );
            }
        }
        string native;
        IReadOnlyList<string> androidLibraries = [];
        if (platform == "android")
        {
            native = packagedCore ?? Path.Combine(cargoOutput, target, "release/libcore.so");
            androidLibraries = await BuildManagedAndroidRunner(app, plugins, output, requirements);
        }
        else
        {
            var sdk = platform == "ios" ? (physicalIos ? "iphoneos" : "iphonesimulator") : "macosx";
            var triple =
                platform == "ios"
                    ? (physicalIos ? "arm64-apple-ios16.0" : "arm64-apple-ios16.0-simulator")
                    : "arm64-apple-macos13.0";
            var runner = Path.Combine(output, "Runner.o");
            await Exec(
                "xcrun",
                [
                    "--sdk",
                    sdk,
                    "clang",
                    "-target",
                    triple,
                    "-fobjc-arc",
                    "-Dmain=dotnative_runner_main",
                    "-c",
                    Path.Combine(
                        app.Directory,
                        "Platform",
                        platform == "ios" ? "iOS" : "Mac",
                        "Runner/main.m"
                    ),
                    "-o",
                    runner,
                ]
            );
            var plugin = await BuildApplePlugins(
                plugins,
                output,
                physicalIos,
                platform == "ios" ? "ios" : "mac",
                requirements
            );
            var extraObjects = new List<string>();
            if (app.Startup == "Counter.Program")
            {
                var deviceInfo = Path.Combine(output, "DeviceInfo.o");
                await Exec(
                    "xcrun",
                    [
                        "--sdk",
                        sdk,
                        "clang",
                        "-target",
                        triple,
                        "-fobjc-arc",
                        "-c",
                        Path.Combine(Root, "plugins/DotNative.DeviceInfo/native/ios/device_info.m"),
                        "-o",
                        deviceInfo,
                    ]
                );
                extraObjects.Add(deviceInfo);
            }
            native = Path.Combine(output, "libdotnative.a");
            await Exec(
                "xcrun",
                [
                    "libtool",
                    "-static",
                    "-o",
                    native,
                    skiaLibrary
                        ?? packagedCore
                        ?? Path.Combine(cargoOutput, target, "release/libcore.a"),
                    runner,
                    .. extraObjects,
                    .. (plugin is null ? [] : new[] { plugin }),
                ]
            );
        }
        var project = await WriteManagedProject(
            app,
            platform,
            dotnet,
            output,
            native,
            androidLibraries,
            requirements,
            skiaLibrary,
            plugins.Select(plugin => plugin.Directory),
            target
        );
        var arguments = new List<string>
        {
            publishProfile is null ? "build" : "publish",
            project,
            "-c",
            "Release",
            "-p:RuntimeIdentifier=" + rid,
            "-p:DotNativeBindingsPlatform=" + platform,
            "-p:DotNativeDevelopment=true",
            "-p:DotNativeSourceRoot=" + Root,
            "-p:DotNativeManagedBuildRoot=" + Path.Combine(output, "build"),
            "-p:DirectoryBuildPropsPath=" + Path.Combine(Root, "eng/DotNative.Managed.props"),
        };
        if (physicalIos && publishProfile is null)
        {
            AddDeviceSigning(arguments, team);
        }
        if (platform == "android")
        {
            arguments.Add("-p:AndroidSdkDirectory=" + AndroidSdkDirectory());
            if (Environment.GetEnvironmentVariable("JAVA_HOME") is { Length: > 0 } java)
                arguments.Add("-p:JavaSdkDirectory=" + JavaSdkDirectory(java));
        }
        if (publishProfile is not null)
        {
            arguments.Add("-maxcpucount:1");
            arguments.AddRange(publishProfile.BuildArguments());
        }
        arguments.AddRange(toolchainArguments ?? []);
        await Exec(dotnet, arguments.ToArray());
        var buildOutput = Path.Combine(
            output,
            "build",
            app.Name,
            "bin/Release",
            ManagedTargetFramework(platform),
            rid
        );
        if (publishProfile is not null)
        {
            var extension = platform == "ios" ? "*.ipa" : "*-Signed.aab";
            var packages = Directory.GetFiles(buildOutput, extension, SearchOption.AllDirectories);
            if (packages.Length == 0)
                throw new FileNotFoundException(
                    "The SDK did not produce the requested signed release package: " + extension
                );
            if (platform == "ios")
                foreach (var ipa in packages)
                    await AppleBundleIdentity.CheckArchive(
                        ipa,
                        app.ApplicationId,
                        ReadBundleIdentifier
                    );
            foreach (var package in packages)
            {
                using var stream = File.OpenRead(package);
                var digest = Convert
                    .ToHexString(System.Security.Cryptography.SHA256.HashData(stream))
                    .ToLowerInvariant();
                File.WriteAllText(
                    package + ".sha256",
                    digest + "  " + Path.GetFileName(package) + "\n"
                );
                Console.WriteLine("Signed release package: " + package);
            }
            return 0;
        }
        if (platform == "android")
        {
            var apk = Path.Combine(buildOutput, app.ApplicationId + "-Signed.apk");
            if (!File.Exists(apk))
                throw new FileNotFoundException(
                    "The Android SDK did not produce a signed APK.",
                    apk
                );
            Console.WriteLine($"Managed Mono + {renderer} renderer APK: " + apk);
            if (buildOnly)
                return 0;
            var adb = Path.Combine(AndroidSdkDirectory(), "platform-tools/adb");
            string[] selector = device is null ? [] : ["-s", device];
            await Exec(adb, [.. selector, "install", "-r", apk]);
            await Exec(adb, [.. selector, "shell", "am", "force-stop", app.ApplicationId]);
            await Exec(
                adb,
                [
                    .. selector,
                    "shell",
                    "am",
                    "start",
                    "-n",
                    app.ApplicationId + "/com.dotnative.runtime.NativeHost",
                ]
            );
        }
        else
        {
            return await RunAppleBundle(
                buildOutput,
                app,
                platform,
                physicalIos,
                buildOnly,
                device,
                $"Managed .NET + {renderer} renderer"
            );
        }
        return 0;
    }

    private static string JavaSdkDirectory(string home)
    {
        var bundle = Path.Combine(home, "libexec/openjdk.jdk/Contents/Home");
        return Directory.Exists(bundle) ? bundle : home;
    }

    private static string AndroidSdkDirectory() =>
        Environment.GetEnvironmentVariable("ANDROID_HOME")
        ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Library/Android/sdk"
        );

    private static async Task<IReadOnlyList<string>> BuildManagedAndroidRunner(
        BindingsProject app,
        List<PluginProject> plugins,
        string output,
        NativeRequirements requirements
    )
    {
        var runner = Path.Combine(output, "Android");
        StageAndroidRunner(app.Directory, runner);
        StageAndroidPlugins(
            plugins,
            runner,
            requirements,
            Path.Combine(app.Directory, "Platform/Android/app/build.gradle")
        );
        var rootGradle = Path.Combine(runner, "build.gradle");
        File.WriteAllText(
            rootGradle,
            File.ReadAllText(rootGradle).Replace("com.android.application", "com.android.library")
        );
        var gradle = Path.Combine(runner, "app/build.gradle");
        var source = AndroidLibraryGradle.Rewrite(File.ReadAllText(gradle));
        source += """

// The .NET Android SDK owns the runtime and final APK. Export native runner dependencies.
 tasks.register('exportDotNativeDependencies') {
     dependsOn 'assembleRelease'
     doLast {
         project.sync {
             from configurations.releaseRuntimeClasspath
             into layout.buildDirectory.dir('dotnative-dependencies')
         }
     }
 }
""";
        File.WriteAllText(gradle, source);
        await Exec(
            "bash",
            [
                "./gradlew",
                "--console=plain",
                ":app:exportDotNativeDependencies",
                "-PdotNativeLibraryName=core",
            ],
            runner
        );
        var archive = Path.Combine(runner, "app/build/outputs/aar/app-release.aar");
        if (!File.Exists(archive))
            throw new FileNotFoundException("Native runner AAR was not produced.", archive);
        var dependencies = Path.Combine(runner, "app/build/dotnative-dependencies");
        var files = Directory.EnumerateFiles(dependencies).ToArray();
        // Guava embeds ListenableFuture; AndroidX's standalone compatibility jar is redundant.
        var hasGuava = files.Any(path =>
            Path.GetFileName(path).StartsWith("guava-", StringComparison.Ordinal)
        );
        return new[] { archive }
            .Concat(
                Directory
                    .EnumerateFiles(dependencies)
                    .Where(path => Path.GetExtension(path) is ".aar" or ".jar")
                    .Where(path =>
                        !hasGuava
                        || !Path.GetFileName(path)
                            .StartsWith("listenablefuture-", StringComparison.Ordinal)
                    )
            )
            .ToArray();
    }
}
