using System.Text.Json;

/// <summary>Host double: files, directories and tool results are declared, never executed.</summary>
internal sealed class FakeProbe : IToolchainProbe
{
    internal readonly Dictionary<string, string> Files = new(StringComparer.Ordinal);
    internal readonly HashSet<string> Folders = new(StringComparer.Ordinal);
    internal readonly Dictionary<string, ProbeResult> Tools = new(StringComparer.Ordinal);
    internal readonly Dictionary<string, string> Variables = new(StringComparer.Ordinal);
    internal readonly HashSet<string> Writable = new(StringComparer.Ordinal);
    internal readonly List<string> Invocations = [];

    public bool IsMacOS { get; init; } = true;
    public bool IsWindows { get; init; }
    public bool IsLinux { get; init; }

    public string? Environment(string name) => Variables.GetValueOrDefault(name);

    // The fixtures model a Unix filesystem even when the test runner is Windows.
    internal static string UnixPath(string path) => path.Replace('\\', '/');

    public bool FileExists(string path) => Files.ContainsKey(UnixPath(path));

    public bool DirectoryExists(string path) => Folders.Contains(UnixPath(path).TrimEnd('/'));

    public IEnumerable<string> Directories(string path, string pattern = "*")
    {
        var glob = new System.Text.RegularExpressions.Regex(
            "^" + System.Text.RegularExpressions.Regex.Escape(pattern).Replace("\\*", ".*") + "$"
        );
        return Folders
            .Where(f => UnixPath(Path.GetDirectoryName(f)!) == UnixPath(path).TrimEnd('/'))
            .Where(f => glob.IsMatch(Path.GetFileName(f)))
            .ToArray();
    }

    public string? ReadText(string path) => Files.GetValueOrDefault(UnixPath(path));

    public bool IsWritable(string directory) => Writable.Contains(UnixPath(directory));

    public ProbeResult? Run(string file, params string[] args)
    {
        var key = string.Join(' ', [file, .. args]);
        Invocations.Add(key);
        return Tools.GetValueOrDefault(key);
    }

    public string? Which(string name) => name == "dotnet" ? "/sdk/dotnet" : null;

    internal void Folder(string path)
    {
        for (
            var p = path;
            !string.IsNullOrEmpty(p) && UnixPath(p) != "/";
            p = Path.GetDirectoryName(p)
        )
            Folders.Add(UnixPath(p));
    }

    internal void File(string path, string content)
    {
        Folder(Path.GetDirectoryName(path)!);
        Files[UnixPath(path)] = content;
    }

    internal void Tool(string command, string output, int exit = 0, string error = "") =>
        Tools[command] = new ProbeResult(exit, output, error);

    internal void Xcode(string app, string version, string build = "1A1")
    {
        Folder(app);
        File(
            app + "/Contents/version.plist",
            $"<plist><dict><key>CFBundleShortVersionString</key><string>{version}</string><key>ProductBuildVersion</key><string>{build}</string></dict></plist>"
        );
    }

    internal void MacPack(string tpv, string packVersion, string recommended)
    {
        var dir = $"/sdk/packs/Microsoft.macOS.Sdk.net10.0_{tpv}/{packVersion}";
        File(
            dir + "/targets/Microsoft.macOS.Sdk.Versions.props",
            $"<Project><PropertyGroup><_RecommendedXcodeVersion>{recommended}</_RecommendedXcodeVersion></PropertyGroup></Project>"
        );
    }

    internal static FakeProbe AppleHost()
    {
        var probe = new FakeProbe();
        probe.Variables["HOME"] = "/Users/dev";
        probe.Tool("/sdk/dotnet --version", "10.0.300\n");
        probe.Tool("dotnet --version", "10.0.300\n");
        probe.Tool("/sdk/dotnet --list-sdks", "10.0.300 [/sdk/sdk]\n");
        probe.File("/sdk/metadata/workloads/10.0.300/InstalledWorkloads/macos", "");
        probe.MacPack("26.5", "26.5.10315", "26.6");
        probe.Tool(
            "xcode-select -p",
            Path.Combine("/Applications/Xcode.app", "Contents", "Developer") + "\n"
        );
        return probe;
    }
}

internal static class CliToolingTests
{
    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    private static T Throws<T>(Action action, string message)
        where T : Exception
    {
        try
        {
            action();
        }
        catch (T error)
        {
            return error;
        }
        throw new Exception("Expected " + typeof(T).Name + ": " + message);
    }

    internal static void Run()
    {
        Parser();
        Redaction();
        XcodeSelection();
        WorkloadDetection();
        DoctorOutput();
        var probe = new FakeProbe();
        probe.Variables["ANDROID_HOME"] = "/sdk";
        probe.Folder("/sdk");
        probe.Files["/sdk/cmdline-tools/latest/bin/sdkmanager"] = "";
        var plan = Doctor
            .Repairs(
                probe,
                [
                    new("Android", "NDK", CheckStatus.Error, "missing", "ignored"),
                    new(
                        "iOS",
                        ".NET workload",
                        CheckStatus.Warning,
                        "missing",
                        "never execute text"
                    ),
                    new("other", "unknown", CheckStatus.Error, "missing", "untrusted command"),
                    new("Android", "adb", CheckStatus.Ok, "ok"),
                ],
                new DoctorOptions()
            )
            .ToArray();
        Require(
            plan.Length == 2
                && plan[0].Args.Single() == "ndk;" + Doctor.AndroidNdk
                && plan[1].Args.SequenceEqual(new[] { "workload", "install", "ios" }),
            "typed doctor repairs"
        );
        Require(
            CommandLine.Parse(CliCommands.Doctor, ["--fix", "--yes"]).Has("--yes"),
            "doctor fix"
        );
        Require(
            CommandLine
                .Parse(CliCommands.Publish, ["--bundle", "--icon", "My Icon.png"])
                .Has("--bundle"),
            "auto Mac bundle"
        );
        ManifestFragments();
        AndroidLibraryGradleRewrite();
    }

    private static void AndroidLibraryGradleRewrite()
    {
        using var reader = new StreamReader(
            typeof(CliToolingTests).Assembly.GetManifestResourceStream("FniApp.gradle")!
        );
        var fni = reader.ReadToEnd();
        Require(
            fni.Contains("apply plugin: 'com.google.firebase.crashlytics'"),
            "FNI fixture must exercise conditional Crashlytics"
        );
        var library = AndroidLibraryGradle.Rewrite(fni);
        Require(
            !library.Contains("com.google.firebase.crashlytics"),
            "conditional Crashlytics leaked"
        );
        Require(library.Contains("com.android.library"), "runner must be a library");
        Require(!library.Contains("applicationId "), "runner must omit applicationId");
        Require(library.Contains("apply from: pluginDependencies"), "keep staged dependencies");

        const string plugins = """
            id 'com.google.firebase.crashlytics' version '3.0.8'
            id "com.google.gms.google-services"
            apply plugin: "com.google.gms.google-services"
            apply plugin: 'org.jetbrains.kotlin.android'
            implementation "com.google.firebase:firebase-crashlytics"
            """;
        var filtered = AndroidLibraryGradle.Rewrite(plugins);
        Require(
            !filtered.Contains("com.google.gms.")
                && !filtered.Contains("com.google.firebase.crashlytics"),
            "application-only plugin survived"
        );
        Require(filtered.Contains("org.jetbrains.kotlin.android"), "keep unrelated plugins");
        Require(filtered.Contains("firebase-crashlytics"), "keep Firebase runtime dependency");
        Console.WriteLine("PASS Android bindings library excludes application-only Gradle plugins");
    }

    private static void ManifestFragments()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "dn-manifest-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(Path.Combine(directory, "Platform/Android"));
        try
        {
            File.WriteAllText(
                AndroidManifestFragments.FragmentPath(directory),
                "<manifest xmlns:android=\"http://schemas.android.com/apk/res/android\"><queries><package android:name=\"com.example.maps\"/></queries><uses-permission android:name=\"android.permission.INTERNET\"/></manifest>"
            );
            var manifest = System.Xml.Linq.XDocument.Parse(
                "<manifest xmlns:android=\"http://schemas.android.com/apk/res/android\"><uses-permission android:name=\"android.permission.INTERNET\"/><queries><package android:name=\"com.other\"/></queries><application/></manifest>"
            );
            var fragments = new[] { AndroidManifestFragments.FragmentPath(directory) };
            AndroidManifestFragments.Merge(manifest, fragments);
            AndroidManifestFragments.Merge(manifest, fragments);
            var root = manifest.Root!;
            Require(root.Elements("queries").Count() == 1, "queries are merged into one element");
            Require(
                root.Element("queries")!.Elements("package").Count() == 2,
                "plugin package added once"
            );
            Require(root.Elements("uses-permission").Count() == 1, "duplicate permission skipped");
            Require(root.Elements().Last().Name == "application", "application stays last");
            Console.WriteLine("PASS plugin Android manifest fragments merge idempotently");
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static void Parser()
    {
        var run = CommandLine.Parse(
            CliCommands.Run,
            ["mac", "--bindings", "--project=Samples/Counter", "--renderer", "SKIA", "--build-only"]
        );
        Require(
            run.Positional(0) == "mac" && run.Has("--bindings") && run.Has("--build-only"),
            "flags"
        );
        Require(
            !BindingsRequest.From(run).CompressApk,
            "Default packaging must preserve direct loading"
        );
        var compressed = BindingsRequest.From(
            CommandLine.Parse(
                CliCommands.Run,
                ["android", "--bindings", "--release", "--compress-apk"]
            )
        );
        Require(compressed.Release && compressed.CompressApk, "Release APK compression");
        Require(run.Value("--project") == "Samples/Counter", "inline value");
        Require(run.Value("--renderer") == "SKIA", "case-insensitive allowed value");
        Require(
            !CommandLine.Parse(CliCommands.Run, ["--hot-reload"]).Has("--bindings"),
            "optional platform"
        );
        Require(CommandLine.Parse(CliCommands.Run, ["mac", "--help"]).HelpRequested, "help");
        Require(
            CommandLine.Parse(CliCommands.Run, ["-h"]).HelpRequested,
            "short help skips validation"
        );

        var unknown = Throws<CliUsageException>(
            () => CommandLine.Parse(CliCommands.Run, ["mac", "--bindigns"]),
            "unknown option"
        );
        Require(
            unknown.Message.Contains("Did you mean --bindings?") && unknown.Command == "run",
            unknown.Message
        );
        Throws<CliUsageException>(
            () => CommandLine.Parse(CliCommands.Run, ["mac", "--project"]),
            "missing value"
        );
        Throws<CliUsageException>(
            () => CommandLine.Parse(CliCommands.Run, ["mac", "--project", "--bindings"]),
            "option taken as value"
        );
        Throws<CliUsageException>(
            () => CommandLine.Parse(CliCommands.Run, ["mac", "--bindings=yes"]),
            "flag value"
        );
        Throws<CliUsageException>(
            () => CommandLine.Parse(CliCommands.Run, ["mac", "--device", "a", "--device", "b"]),
            "duplicate"
        );
        Throws<CliUsageException>(
            () => CommandLine.Parse(CliCommands.Run, ["tvos"]),
            "invalid platform"
        );
        Throws<CliUsageException>(
            () => CommandLine.Parse(CliCommands.Run, ["mac", "extra"]),
            "extra positional"
        );
        Throws<CliUsageException>(
            () => CommandLine.Parse(CliCommands.Run, ["mac", "--runtime", "jit"]),
            "invalid runtime"
        );
        Require(
            CommandLine.Parse(CliCommands.Publish, ["--project", "x"]).Positional(0) is null,
            "implicit desktop platform"
        );
        DesktopPublish();
        var hot = CommandLine.Parse(CliCommands.Run, ["ios", "--hot-reload", "--build-only"]);
        Throws<CliUsageException>(
            () => hot.RejectAll(["--build-only"], "with --hot-reload"),
            "mode reject"
        );
        var literal = Throws<CliUsageException>(
            () => CommandLine.Parse(CliCommands.Run, ["mac", "--", "--literal"]),
            "-- separator"
        );
        Require(literal.Message.Contains("Unexpected argument '--literal'"), literal.Message);

        var (command, rest) = CliCommands.Find(["plugin", "run", "ios", "--project", "p"]);
        Require(command == CliCommands.PluginRun && rest.Length == 3, "multi-word command");
        Require(
            CliCommands.Find(["plugin"]).Command is null
                && CliCommands.GroupHelp("plugin") is not null,
            "group"
        );
        Require(
            CliCommands.Find(["devices", "--all"]).Command == CliCommands.Devices,
            "single word"
        );

        var help = CommandLine.FormatHelp(CliCommands.Run).ReplaceLineEndings("\n");
        Require(
            help.Contains("Usage:\n  dotnative run [ios|android|mac|windows|linux] [options]"),
            help
        );
        Require(help.Contains("--xcode <path>") && help.Contains("-h, --help"), "options listed");
        Require(!help.Contains("--preview-worker"), "hidden option leaked");
        var overview = CommandLine.FormatOverview(CliCommands.All, CliCommands.Footer);
        Require(overview.Contains("  doctor ") && overview.Contains("plugin run"), "overview");
        Require(!overview.Contains("bindings-demo"), "hidden command leaked");
        foreach (var each in CliCommands.All)
            Require(
                CommandLine.FormatHelp(each).Contains("dotnative " + each.Name),
                "help for " + each.Name
            );
        Console.WriteLine(
            "PASS CLI parser: inline/flag values, allowed values, unknown-option suggestions, duplicates, positionals, mode conflicts, multi-word commands and help formatting"
        );
    }

    private static void DesktopPublish()
    {
        var publish = CommandLine.Parse(
            CliCommands.Publish,
            ["windows", "--project", "./MyApp", "--arch", "ARM64", "--output=dist"]
        );
        Require(
            publish.Positional(0) == "windows"
                && publish.Value("--arch") == "ARM64"
                && publish.Value("--output") == "dist",
            "desktop publish options"
        );
        Throws<CliUsageException>(
            () => CommandLine.Parse(CliCommands.Publish, ["linux", "--arch", "x86"]),
            "unsupported publish architecture"
        );
        var mac = CommandLine.Parse(CliCommands.Publish, ["mac", "--output", "Mac Dist"]);
        Require(
            mac.Positional(0) == "mac"
                && mac.Value("--output") == "Mac Dist"
                && !mac.Has("--publish-profile"),
            "single macOS executable without mobile profile"
        );
        // Desktop publishing needs no signing profile; mobile-only and
        // desktop-only options are rejected by the other family.
        var mobile = CommandLine.Parse(CliCommands.Publish, ["ios", "--arch", "arm64"]);
        Throws<CliUsageException>(
            () => mobile.RejectAll(CliCommands.DesktopPublishOptions, "with publish ios|android"),
            "desktop option on mobile publish"
        );
        var help = CommandLine.FormatHelp(CliCommands.Publish);
        Require(
            help.Contains("publish windows")
                && help.Contains("--arch")
                && help.Contains("core.dll"),
            "publish help documents the desktop folder"
        );

        var windows = DesktopPublishTarget.Resolve("windows", "arm64");
        Require(
            windows
                == new DesktopPublishTarget(
                    "windows",
                    "arm64",
                    "win-arm64",
                    "aarch64-pc-windows-msvc",
                    "net10.0-windows10.0.19041.0",
                    "core.dll",
                    ".exe"
                ),
            "Windows ARM64 publish target"
        );
        Require(
            DesktopPublishTarget.Resolve("windows", "x64").RustTarget == "x86_64-pc-windows-msvc",
            "Windows x64 Rust target"
        );
        var linux = DesktopPublishTarget.Resolve("linux", "x64");
        Require(
            linux
                == new DesktopPublishTarget(
                    "linux",
                    "x64",
                    "linux-x64",
                    "x86_64-unknown-linux-gnu",
                    "net10.0",
                    "libcore.so",
                    ""
                ),
            "Linux x64 publish target"
        );
        Require(
            DesktopPublishTarget.Resolve("linux", "arm64").RuntimeIdentifier == "linux-arm64",
            "Linux ARM64 runtime identifier"
        );
        Throws<ArgumentException>(
            () => DesktopPublishTarget.Resolve("linux", "x86"),
            "unsupported architecture"
        );
        Throws<ArgumentException>(
            () => DesktopPublishTarget.Resolve("mac", "arm64"),
            "unsupported desktop platform"
        );
        // Symbols and link inputs stay out of the shipped folder.
        Require(
            DesktopPublishTarget.IsSymbolFile("MyApp.pdb")
                && DesktopPublishTarget.IsSymbolFile("MyApp.dbg")
                && !DesktopPublishTarget.IsSymbolFile("MyApp.exe")
                && !DesktopPublishTarget.IsSymbolFile("libcore.so"),
            "symbol files"
        );
        Require(
            DesktopPublishTarget.IsBuildByproduct("DotNative.WinUI.lib")
                && DesktopPublishTarget.IsBuildByproduct("DotNative.WinUI.exp")
                && !DesktopPublishTarget.IsBuildByproduct("DotNative.WinUI.dll")
                && !DesktopPublishTarget.IsBuildByproduct("resources.pri"),
            "build by-products"
        );
        Console.WriteLine(
            "PASS desktop publish: option parsing, mobile/desktop option separation, targets for win/linux x64/arm64 and shipped-file filtering"
        );
    }

    private static void Redaction()
    {
        var text = CommandText.Format(
            "dotnet",
            [
                "publish",
                "/path with space/App.csproj",
                "-p:AndroidSigningStorePass=hunter2",
                "-p:CodesignKey=Apple Development",
                "/p:ApiKey=abc",
                "--token",
                "secret-value",
                "--password=pw",
                "https://user:pat@example.com/repo.git",
                "-p:DotNativeDevelopment=true",
                "a",
                "b",
                "c",
                "d",
                "e",
            ]
        );
        Require(
            !text.Contains("hunter2") && !text.Contains("abc") && !text.Contains("secret-value"),
            text
        );
        Require(!text.Contains("pw ") && !text.Contains(":pat@"), text);
        Require(
            text.Contains("-p:AndroidSigningStorePass=***") && text.Contains("--token ***"),
            text
        );
        var quote = OperatingSystem.IsWindows() ? '"' : '\'';
        Require(
            text.Contains($"{quote}-p:CodesignKey=Apple Development{quote}"),
            "identities stay visible: " + text
        );
        Require(text.Contains($"{quote}/path with space/App.csproj{quote}"), "quoting: " + text);
        Require(text.EndsWith("a b c d e", StringComparison.Ordinal), "full command: " + text);
        Console.WriteLine(
            "PASS subprocess diagnostics: full command, shell quoting and secret redaction"
        );
    }

    private static AppleWorkloadPack Pack(string required = "26.6") =>
        new(
            "macos",
            "Microsoft.macOS.Sdk.net10.0_26.5",
            "26.5.10315",
            "/sdk/packs/x",
            Version.Parse(required),
            "sudo "
        );

    private static XcodeInstall X(string version, string app = "") =>
        new(app.Length > 0 ? app : $"/Applications/Xcode-{version}.app", Version.Parse(version));

    private static void XcodeSelection()
    {
        var x266 = X("26.6");
        var x2661 = X("26.6.1", "/Applications/Xcode-26.6.1.app");
        var x271 = X("27.1", "/Applications/Xcode.app");
        var x280 = X("28.0");
        var x260 = X("26.0");

        // Exact match elsewhere: redirect via DEVELOPER_DIR, keep validation on.
        var exact = XcodePolicy.Choose(Pack(), [x271, x266], x271, new());
        Require(
            exact.Match == XcodeMatch.Exact && exact.Xcode == x266 && exact.Redirected,
            "exact match"
        );
        Require(
            exact.MSBuildArguments.Count == 0 && exact.Warning is null,
            "no validation override when exact"
        );
        Require(
            FakeProbe.UnixPath(exact.Environment["DEVELOPER_DIR"])
                == "/Applications/Xcode-26.6.app/Contents/Developer"
                && exact.Environment["MD_APPLE_SDK_ROOT"] == "/Applications/Xcode-26.6.app",
            "build-scoped Xcode environment"
        );
        // Patch releases match by major.minor; newest patch wins unless the selected one matches.
        Require(
            XcodePolicy.Choose(Pack(), [x266, x2661], x271, new()).Xcode == x2661,
            "newest exact patch"
        );
        var selectedExact = XcodePolicy.Choose(Pack(), [x2661, x266], x266, new());
        Require(
            selectedExact.Xcode == x266
                && !selectedExact.Redirected
                && selectedExact.Environment.Count == 0,
            "selected exact"
        );

        // Only newer Xcodes: proceed with one clear warning and validation disabled.
        var newer = XcodePolicy.Choose(Pack(), [x280, x271], x271, new());
        Require(
            newer.Match == XcodeMatch.Newer && newer.Xcode == x271 && !newer.Redirected,
            "prefer selected newer"
        );
        Require(
            newer.MSBuildArguments.SequenceEqual(["-p:ValidateXcodeVersion=false"]),
            "validation disabled"
        );
        Require(
            newer.Warning!.Contains("built for Xcode 26.6")
                && newer.Warning.Contains("27.1")
                && newer.Warning.Contains("sudo dotnet workload update")
                && newer.Warning.Contains("--strict-xcode"),
            newer.Warning
        );
        Require(
            XcodePolicy.Choose(Pack(), [x280, x271], null, new()).Xcode == x271,
            "closest newer when none selected"
        );

        // Strict: newer is an error naming the source and the fix.
        var strict = Throws<ToolchainException>(
            () =>
                XcodePolicy.Choose(
                    Pack(),
                    [x271],
                    x271,
                    new(Strict: true, StrictSource: "release publishing")
                ),
            "strict newer"
        );
        Require(
            strict.Message.Contains("release publishing")
                && strict.Message.Contains("Install Xcode 26.6"),
            strict.Message
        );
        // Older only / none installed: actionable failure.
        var older = Throws<ToolchainException>(
            () => XcodePolicy.Choose(Pack(), [x260], x260, new()),
            "older"
        );
        Require(
            older.Message.Contains("older") && older.Message.Contains("dotnet workload update"),
            older.Message
        );
        var none = Throws<ToolchainException>(
            () => XcodePolicy.Choose(Pack(), [], null, new()),
            "none"
        );
        Require(
            none.Message.Contains("No Xcode installation was found")
                && none.Message.Contains("26.6"),
            none.Message
        );

        // Explicit override wins over auto-detection and is validated the same way.
        var overridden = XcodePolicy.Choose(
            Pack(),
            [x266],
            x271,
            new(Override: x280, OverrideSource: "--xcode")
        );
        Require(
            overridden.Xcode == x280
                && overridden.Match == XcodeMatch.Newer
                && overridden.Warning!.Contains("--xcode selects"),
            "override newer"
        );
        Require(
            XcodePolicy.Choose(Pack(), [], x271, new(Override: x266)).Match == XcodeMatch.Exact,
            "override exact"
        );
        Throws<ToolchainException>(
            () =>
                XcodePolicy.Choose(
                    Pack(),
                    [],
                    null,
                    new(Override: x260, OverrideSource: "--xcode")
                ),
            "override older"
        );
        Throws<ToolchainException>(
            () =>
                XcodePolicy.Choose(
                    Pack(),
                    [],
                    null,
                    new(Override: x271, Strict: true, StrictSource: "--strict-xcode")
                ),
            "override strict"
        );
        // ValidateXcodeVersion=false in the environment: the user opted out; warn, do not fail.
        var optedOut = XcodePolicy.Choose(Pack(), [x260], x260, new(ValidationDisabled: true));
        Require(
            optedOut.Match == XcodeMatch.Unvalidated && optedOut.Warning is not null,
            "user opt-out"
        );

        // Detection from the filesystem/tool probes, including the cached resolve.
        var probe = FakeProbe.AppleHost();
        probe.Xcode("/Applications/Xcode.app", "27.1", "27A9275");
        probe.Xcode("/Applications/Xcode-26.6.app", "26.6", "17F1");
        probe.Tool(
            "mdfind kMDItemCFBundleIdentifier == 'com.apple.dt.Xcode'",
            "/Applications/Xcode.app\n/Volumes/Old/Xcode-Beta.app\n"
        );
        var installed = AppleToolchains.InstalledXcodes(probe);
        Require(
            installed.Count == 2 && installed[0].Version == new Version(27, 1),
            "installed Xcodes (unreadable skipped)"
        );
        Require(
            AppleToolchains.SelectedXcode(probe)!.Build == "27A9275",
            "selected via xcode-select"
        );
        probe.Variables["DEVELOPER_DIR"] = Path.Combine(
            "/Applications/Xcode-26.6.app",
            "Contents",
            "Developer"
        );
        Require(
            AppleToolchains.SelectedXcode(probe)!.Version == new Version(26, 6),
            "DEVELOPER_DIR honored"
        );
        probe.Variables.Remove("DEVELOPER_DIR");
        var resolved = AppleToolchains.Resolve(probe, "dotnet", "net10.0-macos26.5", new());
        Require(
            resolved.Match == XcodeMatch.Exact
                && FakeProbe.UnixPath(resolved.Xcode.AppPath) == "/Applications/Xcode-26.6.app",
            "resolve exact"
        );
        Require(
            resolved.Pack.PackVersion == "26.5.10315" && resolved.Pack.CommandPrefix == "sudo ",
            "pack + sudo"
        );
        var calls = probe.Invocations.Count;
        Require(
            ReferenceEquals(
                resolved,
                AppleToolchains.Resolve(probe, "dotnet", "net10.0-macos26.5", new())
            ),
            "cached"
        );
        Require(probe.Invocations.Count == calls, "cache avoids re-probing");
        Throws<ToolchainException>(
            () => AppleToolchains.ReadXcodeOrThrow(probe, "/nope.app", "--xcode"),
            "bad --xcode"
        );
        Require(
            AppleToolchains
                .ReadXcode(probe, Path.Combine("/Applications/Xcode.app", "Contents", "Developer"))!
                .Version == new Version(27, 1),
            "developer dir accepted"
        );
        Console.WriteLine(
            "PASS Xcode policy: exact match via DEVELOPER_DIR, newer with warning, strict/older/missing failures, overrides, opt-out, detection and per-run cache"
        );
    }

    private static void WorkloadDetection()
    {
        Require(AppleToolchains.FeatureBand("10.0.302") == "10.0.300", "band");
        Require(
            AppleToolchains.FeatureBand("10.0.100-rc.2.25502.107") == "10.0.100-rc.2",
            "preview band"
        );
        Require(
            AppleToolchains.ParseTargetFramework("net10.0-macos26.5")
                == ("net10.0", "macos", "26.5"),
            "tfm"
        );
        Require(
            AppleToolchains.ParseTargetFramework("net10.0-ios").Version is null,
            "unversioned tfm"
        );

        // Missing workload for the active band (NETSDK1147) even though old packs exist.
        var probe = FakeProbe.AppleHost();
        probe.Files.Remove("/sdk/metadata/workloads/10.0.300/InstalledWorkloads/macos");
        probe.Folder("/sdk/metadata/workloads/10.0.300/InstalledWorkloads");
        var missing = Throws<ToolchainException>(
            () => AppleToolchains.FindPack(probe, "dotnet", "net10.0-macos26.5"),
            "missing workload"
        );
        Require(missing.Message.Contains("sudo dotnet workload install macos"), missing.Message);
        Require(
            missing.Message.Contains("dotnet-install.sh")
                && missing.Message.Contains("--dotnet ~/.dotnet/dotnet"),
            "user-local alternative"
        );

        // Writable SDK: no sudo, no user-local detour.
        probe.Writable.Add("/sdk");
        var writable = Throws<ToolchainException>(
            () => AppleToolchains.FindPack(probe, "dotnet", "net10.0-ios"),
            "ios missing"
        );
        Require(
            writable.Message.Contains("  Install it: dotnet workload install ios")
                && !writable.Message.Contains("dotnet-install.sh"),
            writable.Message
        );

        // Unversioned TFM prefers the newest stable pack; versioned TFM is exact; plist fallback.
        var ios = FakeProbe.AppleHost();
        ios.File("/sdk/metadata/workloads/10.0.300/InstalledWorkloads/ios", "");
        ios.File(
            "/sdk/packs/Microsoft.iOS.Sdk.net10.0_26.5/26.5.10315/Versions.plist",
            "<dict><key>RecommendedXcodeVersion</key>\n<string>26.6</string></dict>"
        );
        ios.File(
            "/sdk/packs/Microsoft.iOS.Sdk.net10.0_27.0/27.0.10417-xcode27.0/targets/Microsoft.iOS.Sdk.Versions.props",
            "<RecommendedXcodeVersion>27.0</RecommendedXcodeVersion>"
        );
        var stable = AppleToolchains.FindPack(ios, "dotnet", "net10.0-ios");
        Require(
            stable.PackVersion == "26.5.10315" && stable.RequiredXcode == new Version(26, 6),
            "stable pack + plist"
        );
        Require(
            AppleToolchains.FindPack(ios, "dotnet", "net10.0-ios27.0").RequiredXcode
                == new Version(27, 0),
            "versioned pack"
        );
        Console.WriteLine(
            "PASS workload detection: feature band metadata, missing workload commands (sudo/user-local), pack selection and Xcode requirement parsing"
        );
    }

    private static void DoctorOutput()
    {
        var checks = new List<DoctorCheck>
        {
            new(".NET", "SDK", CheckStatus.Ok, "active 10.0.300"),
            new(
                "macOS",
                "Xcode compatibility",
                CheckStatus.Warning,
                "built for 26.6",
                "Install Xcode 26.6"
            ),
            new(
                "iOS",
                ".NET workload",
                CheckStatus.Error,
                "not installed",
                "sudo dotnet workload install ios\nThen run doctor"
            ),
            new("Windows", "platform", CheckStatus.Skipped, "requires a Windows host"),
        };
        var text = Doctor
            .FormatText(checks, ["mac", "ios"], unicode: true, color: false)
            .ReplaceLineEndings("\n");
        Require(
            text.Contains("  ✓ SDK")
                && text.Contains("  ! Xcode compatibility")
                && text.Contains("  ✗ .NET workload"),
            text
        );
        Require(
            text.Contains("    → sudo dotnet workload install ios\n      Then run doctor"),
            text
        );
        Require(
            text.Contains("  – platform")
                && text.TrimEnd().EndsWith("1 blocking issue, 1 warning."),
            text
        );
        Require(!text.Contains('\u001b'), "no color when disabled");
        var ascii = Doctor.FormatText(checks, ["mac"], unicode: false);
        Require(
            ascii.Contains("[ok] SDK")
                && ascii.Contains("[x] .NET workload")
                && ascii.Contains("-> sudo"),
            ascii
        );
        Require(
            Doctor.ExitCode(checks) == 1 && Doctor.ExitCode(checks.Take(2).ToList()) == 0,
            "exit code"
        );
        Require(Doctor.FormatText([checks[0]], ["mac"]).Contains("No issues found."), "clean");

        using var json = JsonDocument.Parse(Doctor.FormatJson(checks, ["mac", "ios"]));
        var root = json.RootElement;
        Require(
            !root.GetProperty("ok").GetBoolean() && root.GetProperty("errors").GetInt32() == 1,
            "json summary"
        );
        Require(
            root.GetProperty("checks")[1].GetProperty("status").GetString() == "warning",
            "json status"
        );
        Require(
            root.GetProperty("checks")[0].GetProperty("fix").ValueKind == JsonValueKind.Null,
            "json null fix"
        );

        // Doctor against a fake host: Xcode newer than the workload is a warning, missing Rust target an error.
        var probe = FakeProbe.AppleHost();
        probe.Xcode("/Applications/Xcode.app", "27.1");
        probe.Tool("xcodebuild -version", "Xcode 27.1\n");
        probe.Tool("xcrun --find clang", "/x/clang\n");
        probe.Tool("rustc --version", "rustc 1.94.0 (x 2026-03-02)\n");
        probe.Tool("cargo --version", "cargo 1.94.0\n");
        probe.Tool("rustup target list --installed", "aarch64-apple-darwin\n");
        var mac = Doctor.Run(probe, ["mac"], new DoctorOptions("/sdk/dotnet"));
        Require(
            mac.Single(c => c.Name == "Xcode compatibility").Status == CheckStatus.Warning,
            "doctor newer Xcode"
        );
        Require(
            mac.Single(c => c.Name == "targets").Status == CheckStatus.Ok,
            "mac target present"
        );
        Require(Doctor.ExitCode(mac) == 0, "warnings do not block");
        var ios = Doctor.Run(probe, ["ios"], new DoctorOptions("/sdk/dotnet"));
        var target = ios.Single(c => c.Name == "targets");
        Require(
            target.Status == CheckStatus.Error
                && target.Fix == "rustup target add aarch64-apple-ios-sim aarch64-apple-ios",
            target.Fix ?? ""
        );
        Require(
            ios.Any(c =>
                c.Area == "iOS" && c.Name == ".NET workload" && c.Status == CheckStatus.Warning
            ),
            "ios workload warning"
        );
        var packaged = FakeProbe.AppleHost();
        packaged.Folders.Add("/sdk/renderers/aarch64-apple-darwin");
        var results = Doctor.Run(
            packaged,
            ["mac"],
            new DoctorOptions(RendererDirectory: "/sdk/renderers")
        );
        Require(
            results.Single(c => c.Area == "Rust").Status == CheckStatus.Skipped,
            "prebuilt SDK does not require a Rust installation"
        );
        Require(
            !packaged.Invocations.Any(i => i.StartsWith("rust") || i.StartsWith("cargo")),
            "prebuilt SDK does not launch Rust tools"
        );
        var linux = Doctor.Run(probe, ["linux"], new DoctorOptions("/sdk/dotnet"));
        Require(
            linux.Any(c => c.Area == "Linux" && c.Status == CheckStatus.Skipped),
            "cross-host skipped"
        );
        Require(
            Doctor.Platforms(probe, null).SequenceEqual(["mac", "ios", "android"]),
            "host platforms"
        );
        Console.WriteLine(
            "PASS doctor: status symbols, fix lines, ASCII fallback, JSON schema, exit codes and fake-host checks"
        );
    }
}
