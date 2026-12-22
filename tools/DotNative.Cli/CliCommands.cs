/// <summary>Every public command's shape. Parsing, validation and help derive from these.</summary>
internal static class CliCommands
{
    internal static readonly string[] RunPlatforms = [.. Toolchain.Platforms];
    internal static readonly string[] DoctorPlatforms = [.. RunPlatforms, "all"];

    private static readonly CliOption Project = new(
        "--project",
        "path",
        "App directory or .csproj (default: the current directory's single project, else a sample)."
    );
    private static readonly CliOption Device = new(
        "--device",
        "id",
        "Target device, simulator or emulator ID from 'dotnative devices'."
    );
    private static readonly CliOption Team = new(
        "--team",
        "id",
        "Apple Team ID for physical iOS devices (default: DOTNATIVE_APPLE_TEAM)."
    );
    private static readonly CliOption Renderer = new(
        "--renderer",
        "name",
        "UI renderer; overrides the project's DotNativeRenderer.",
        ["native", "skia"]
    );
    private static readonly CliOption Runtime = new(
        "--runtime",
        "name",
        "Application .NET runtime; overrides DotNativeRuntime/PublishAot.",
        ["nativeaot", "managed"]
    );
    private static readonly CliOption Dotnet = new(
        "--dotnet",
        "path",
        "dotnet executable used for SDK builds (default: dotnet on PATH)."
    );
    private static readonly CliOption ApplicationId = new(
        "--application-id",
        "id",
        "Override the bundle/application identifier (reverse-DNS)."
    );
    private static readonly CliOption Xcode = new(
        "--xcode",
        "path",
        "Xcode.app for Apple SDK builds, used for this build only (default: DOTNATIVE_XCODE, DotNativeXcode, then auto-detect)."
    );
    private static readonly CliOption StrictXcode = new(
        "--strict-xcode",
        null,
        "Fail instead of building with a newer Xcode than the .NET Apple workload was built for."
    );

    private static readonly CliOption Release = new(
        "--release",
        null,
        "Android NativeAOT: build the optimized, non-debuggable Gradle release variant (debug-signed unless the app configures signing)."
    );

    private static readonly CliOption CompressApk = new(
        "--compress-apk",
        null,
        "Android NativeAOT --release: compress DEX and native libraries for direct APK distribution. Installation extracts them to disk."
    );

    internal static readonly string[] BindingsOnlyOptions =
    [
        "--bindings",
        "--build-only",
        "--release",
        "--compress-apk",
        "--runtime",
        "--dotnet",
        "--application-id",
        "--xcode",
        "--strict-xcode",
    ];

    internal static readonly CliCommand Run = new(
        "run",
        "Build and run an app with hot reload or as a platform SDK (bindings) build.",
        [
            new(
                "platform",
                "Target platform; optional with --hot-reload.",
                Required: false,
                RunPlatforms
            ),
        ],
        [
            new("--hot-reload", null, "Run the development preview with C# hot reload."),
            new("--bindings", null, "Build with the .NET platform SDK (implied by --runtime)."),
            Project,
            Device,
            Team,
            Renderer,
            Runtime,
            Dotnet,
            new("--build-only", null, "Build the bindings app without installing or launching it."),
            Release,
            CompressApk,
            ApplicationId,
            Xcode,
            StrictXcode,
            new("--preview-worker", null, "Internal: preview supervisor worker.", Hidden: true),
        ],
        [
            "dotnative run mac --hot-reload --project Samples/Counter",
            "dotnative run ios --bindings --project ./MyApp --device <simulator-UDID>",
            "dotnative run mac --bindings --build-only --project Samples/Counter",
            "dotnative run android --runtime managed --project ./MyApp --device emulator-5554",
        ],
        """
        Modes:
          --hot-reload  Preview over the DevHost; no .NET platform workloads needed.
          --bindings    Platform SDK build (also selected by --runtime, or by
                        --renderer without --hot-reload).

        Apple SDK builds pick an Xcode that matches the .NET Apple workload. A newer
        Xcode is used with a warning unless --strict-xcode (or DotNativeStrictXcode)
        is set. The user's global xcode-select is never changed.
        """
    );

    internal static readonly CliCommand BindingsDemo = new(
        "bindings-demo",
        "Platform SDK build (same as 'run <platform> --bindings').",
        [new("platform", "Target platform.", Required: true, RunPlatforms)],
        [
            Project,
            Device,
            Team,
            Renderer,
            Runtime,
            Dotnet,
            new("--build-only", null, "Build without installing or launching."),
            Release,
            CompressApk,
            ApplicationId,
            Xcode,
            StrictXcode,
        ],
        Hidden: true
    );

    internal static readonly string[] DesktopPublishOptions = ["--arch", "--output", "--runtime"];

    internal static readonly CliCommand Publish = new(
        "publish",
        "Build a release: a signed mobile package, single Mac executable or Windows/Linux folder.",
        [
            new(
                "platform",
                "Target platform (default: current desktop OS).",
                Required: false,
                RunPlatforms
            ),
        ],
        [
            Project,
            new("--bundle", null, "Mac: create an ad-hoc signed .app with metadata."),
            new("--icon", "path", "Mac bundle: use an .icns or square .png icon."),
            new(
                "--single-file",
                null,
                "Windows: package the application as one self-extracting executable."
            ),
            new("--appimage", null, "Linux: package using appimagetool on PATH."),
            Renderer,
            new(
                "--publish-profile",
                "path",
                "Mobile: publish profile (.pubxml) with signing settings (required)."
            ),
            new(
                "--arch",
                "name",
                "Desktop: CPU architecture (default: this machine's).",
                ["x64", "arm64"]
            ),
            new(
                "--output",
                "path",
                "Desktop: output directory (default: <app>/artifacts/publish/<rid>)."
            ),
            Runtime with
            {
                Help =
                    "Windows/Linux: application .NET runtime (default: nativeaot). Mac requires nativeaot. Mobile publishing always uses managed.",
            },
            ApplicationId,
            Dotnet,
            Xcode,
        ],
        [
            "dotnative publish ios --project ./MyApp --renderer native --publish-profile release.pubxml",
            "dotnative publish --project ./MyApp",
            "dotnative publish mac --bundle --icon AppIcon.png --project ./MyApp",
            "dotnative publish windows --project ./MyApp",
            "dotnative publish linux --project ./MyApp --arch arm64 --output ./dist",
        ],
        """
        Mobile (ios, android): builds a signed package with the managed runtime and
        never deploys. Apple release builds always require the exact Xcode the .NET
        iOS workload was built for.

        Mac (mac): builds one ad-hoc signed AppKit executable at <output>/<App>.
        Requires Apple Silicon, Xcode, the native renderer and NativeAOT.
        Use --bundle for a Finder application and --icon for a PNG or ICNS icon.
        By default the CLI detects the current desktop OS when no platform is given.

        Desktop (windows, linux): builds <output>/<App>/ with the application
        executable, the Rust core (core.dll / libcore.so) and, on Windows, the
        WinUI 3 renderer and Windows App SDK runtime. The application runs in one
        process, with no development host. Also writes <App>-<rid>.zip (Windows) or
        .tar.gz (Linux) and a symbols/ folder beside it. Build on the target
        operating system; --arch selects x64 or arm64.
        --single-file (Windows) or --appimage (Linux) replaces the archive.
        """
    );

    internal static readonly CliCommand Mcp = new(
        "mcp",
        "Serve local, read-only developer tools over MCP stdio.",
        [],
        [new("--project", "path", "App directory or .csproj (defaults to the current directory).")]
    );

    internal static readonly CliCommand Devices = new(
        "devices",
        "List simulators, emulators, connected devices and desktop targets.",
        [],
        [new("--all", null, "Include shut-down simulators.")]
    );

    internal static readonly CliCommand Renderers = new(
        "renderers",
        "Compare the available UI renderers.",
        [],
        []
    );

    internal static readonly CliCommand Doctor = new(
        "doctor",
        "Check the SDKs, workloads and native toolchains needed for a platform.",
        [
            new(
                "platform",
                "Platform to check (default: every platform this host can build).",
                Required: false,
                DoctorPlatforms
            ),
        ],
        [
            new("--json", null, "Write machine-readable JSON instead of text."),
            new("--fix", null, "Offer supported fixes and recheck."),
            new("--yes", null, "Approve the displayed --fix plan non-interactively."),
            Dotnet,
            Xcode,
        ],
        ["dotnative doctor", "dotnative doctor ios", "dotnative doctor android --json"],
        "Exit code is 0 when nothing blocks a build, 1 when a required tool is missing."
    );

    internal static readonly CliCommand Crash = new(
        "crash",
        "Symbolicate an Apple arm64 .ips report locally using the matching executable.",
        [new("report", "Apple .ips crash report")],
        [new("--binary", "path", "Path to the exact, unstripped Mach-O executable.")],
        ["dotnative crash App.ips --binary ./App.app/Contents/MacOS/App"]
    );

    internal static readonly CliCommand Restore = new(
        "restore",
        "Clone pinned dotnative.dependencies.props repositories and restore NuGet packages.",
        [],
        [Project with { Help = "App directory or .csproj (required)." }]
    );

    internal static readonly CliCommand PluginAdd = new(
        "plugin add",
        "Reference a local plugin project or versioned package and register it with DI.",
        [new("plugin", "Plugin directory, .csproj or Package.Id@version")],
        [
            Project,
            new(
                "--registration",
                "Namespace.AddMethod",
                "Specify a custom or ambiguous service registration."
            ),
            Dotnet,
        ],
        ["dotnative plugin add ../Trail.Device --project ./MyApp"]
    );

    internal static readonly CliCommand PluginNew = new(
        "plugin new",
        "Scaffold a plugin with an example app.",
        [],
        [
            new("--name", "Name", "Plugin name, e.g. Acme.Device (required)."),
            new("--output", "path", "Directory to create (required)."),
            new(
                "--kind",
                "kind",
                "Plugin implementation kind (default: native).",
                ["native", "managed"]
            ),
        ],
        ["dotnative plugin new --name Acme.Device --output ./Acme.Device"]
    );

    internal static readonly CliCommand PluginPlan = new(
        "plugin plan",
        "Resolve mobile permissions and native dependencies as JSON without compiling the app.",
        [],
        [
            new("--project", "path", "Application directory or .csproj (required)."),
            new("--platform", "platform", "Mobile target (required).", ["android", "ios"]),
        ],
        ["dotnative plugin plan --project . --platform ios"]
    );

    internal static readonly CliCommand PluginBuild = new(
        "plugin build",
        "Build a desktop plugin's native link input.",
        [],
        [
            new("--project", "path", "Plugin directory or .csproj (required)."),
            new(
                "--platform",
                "platform",
                "Desktop platform (required).",
                ["mac", "windows", "linux"]
            ),
        ]
    );

    internal static readonly CliCommand PluginGenerate = new(
        "plugin generate",
        "Generate native contract files and dotnative/contracts.lock from the plugin's C# contracts.",
        [],
        [
            new(
                "--project",
                "path",
                "Plugin directory or .csproj (default: the current directory)."
            ),
            new(
                "--check",
                null,
                "Write nothing; exit non-zero and list what is stale or missing (for CI)."
            ),
        ],
        [
            "dotnative plugin generate --project ./Acme.Maps",
            "dotnative plugin generate --project ./Acme.Maps --check",
        ],
        """
        Reads the [NativeChannel] / [NativeCallback] interfaces and their records and enums from the
        project's C# sources, reports DNCH contract errors, writes the native glue next to the
        hand-written sources and records each contract hash and generated file hash in
        dotnative/contracts.lock. Builds fail with DNCH100 while the lock is stale.
        """
    );

    internal static readonly CliCommand PluginRun = new(
        "plugin run",
        "Run a plugin's example app.",
        [new("platform", "Target platform.", Required: true, RunPlatforms)],
        [
            new("--project", "path", "Plugin directory (required)."),
            Device,
            Team,
            Renderer,
            Runtime,
            Dotnet,
            new("--build-only", null, "Build without installing or launching (bindings plugins)."),
            Xcode,
            StrictXcode,
        ],
        ["dotnative plugin run ios --project ./Acme.Device"]
    );

    internal static readonly CliCommand CoreAdd = new(
        "core add",
        "Register an existing C header for automatic bindings without editing the project.",
        [new("header", "Path to a C header.")],
        [
            Project,
            new("--library", "name", "Native library (default: header stem)."),
            new("--namespace", "name", "Managed namespace (default: project root namespace)."),
            new("--class", "type", "Managed class (default: library in PascalCase + Native)."),
            new("--platform", "name", "Limit generation to one platform.", CoreProject.Platforms),
        ],
        [
            "dotnative core add ../core/cove.h",
            "dotnative core add ../ffi/api.h --library chat --platform mac",
        ]
    );
    internal static readonly CliCommand CoreList = new(
        "core list",
        "List automatically discovered and registered C headers.",
        [],
        [Project]
    );

    private static readonly CliOption[] CoreOptions =
    [
        new("--header", "path", "C header declaring the core ABI (required)."),
        new("--library", "name", "Native library name for LibraryImport (required)."),
        new("--namespace", "name", "C# namespace for the bindings (required)."),
        new("--class", "name", "Name of the generated static C# class (required)."),
    ];

    private const string CoreExample =
        "--header core/cove.h --library cove --namespace SharedCoreDemo --class CoveNative";

    internal static readonly CliCommand CoreInspect = new(
        "core inspect",
        "Preview C# bindings for a C header on standard output.",
        [],
        CoreOptions,
        ["dotnative core inspect " + CoreExample],
        "Requires Clang. Does not write source files."
    );

    internal static readonly CliCommand CoreGenerate = new(
        "core generate",
        "Generate C# LibraryImport bindings from a C header using Clang.",
        [],
        [
            .. CoreOptions,
            new("--output", "path", "Destination .g.cs file (required)."),
            new("--check", null, "Fail on missing or stale output without writing files."),
        ],
        [
            "dotnative core generate " + CoreExample + " --output CoveNative.g.cs",
            "dotnative core generate " + CoreExample + " --output CoveNative.g.cs --check",
        ],
        "Only files marked by this generator can be replaced. Enable unsafe code in the consuming project."
    );

    internal static readonly CliCommand[] All =
    [
        Run,
        Doctor,
        Devices,
        Mcp,
        Renderers,
        Publish,
        Restore,
        Crash,
        CoreAdd,
        CoreList,
        CoreInspect,
        CoreGenerate,
        PluginAdd,
        PluginNew,
        PluginBuild,
        PluginPlan,
        PluginGenerate,
        PluginRun,
        BindingsDemo,
    ];

    internal const string Footer =
        "Android NativeAOT bindings are experimental; desktop releases use 'dotnative publish mac|windows|linux'.\nRequires the .NET 10 SDK and platform build tools; run 'dotnative doctor' to check them.";

    /// <summary>Finds the longest command name that prefixes the arguments ("plugin run" before "plugin").</summary>
    internal static (CliCommand? Command, string[] Remaining) Find(string[] args)
    {
        foreach (var command in All.OrderByDescending(c => c.Name.Count(ch => ch == ' ')))
        {
            var words = command.Name.Split(' ');
            if (
                args.Length >= words.Length
                && words.Select((word, index) => args[index] == word).All(match => match)
            )
                return (command, args[words.Length..]);
        }
        return (null, args);
    }

    /// <summary>Help for a group prefix such as "plugin".</summary>
    internal static string? GroupHelp(string prefix)
    {
        var members = All.Where(c => c.Name.StartsWith(prefix + " ", StringComparison.Ordinal))
            .ToArray();
        if (members.Length == 0)
            return null;
        var column = members.Max(c => c.Name.Length) + 2;
        return $"Usage: dotnative {prefix} <command> [options]\n\nCommands:\n"
            + string.Join("\n", members.Select(c => "  " + c.Name.PadRight(column) + c.Summary))
            + $"\n\nRun 'dotnative {prefix} <command> --help' for its options.\n";
    }
}
