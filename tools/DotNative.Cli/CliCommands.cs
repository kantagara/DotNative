/// <summary>Every public command's shape. Parsing, validation and help derive from these.</summary>
internal static class CliCommands
{
    internal static readonly string[] RunPlatforms = ["ios", "android", "mac", "windows", "linux"];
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

    internal static readonly string[] BindingsOnlyOptions =
    [
        "--bindings",
        "--build-only",
        "--release",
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
            ApplicationId,
            Xcode,
            StrictXcode,
        ],
        Hidden: true
    );

    internal static readonly CliCommand Publish = new(
        "publish",
        "Build a signed mobile release package (managed runtime; never deploys).",
        [new("platform", "Mobile platform.", Required: true, ["ios", "android"])],
        [
            Project,
            Renderer,
            new(
                "--publish-profile",
                "path",
                "Publish profile (.pubxml) with signing settings (required)."
            ),
            ApplicationId,
            Dotnet,
            Xcode,
        ],
        [
            "dotnative publish ios --project ./MyApp --renderer native --publish-profile release.pubxml",
        ],
        "Apple release builds always require the exact Xcode the .NET iOS workload was built for."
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
        [new("--json", null, "Write machine-readable JSON instead of text."), Dotnet, Xcode],
        ["dotnative doctor", "dotnative doctor ios", "dotnative doctor android --json"],
        "Exit code is 0 when nothing blocks a build, 1 when a required tool is missing."
    );

    internal static readonly CliCommand Restore = new(
        "restore",
        "Clone pinned dotnative.dependencies.props repositories and restore NuGet packages.",
        [],
        [Project with { Help = "App directory or .csproj (required)." }]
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

    internal static readonly CliCommand[] All =
    [
        Run,
        Doctor,
        Devices,
        Renderers,
        Publish,
        Restore,
        PluginNew,
        PluginBuild,
        PluginRun,
        BindingsDemo,
    ];

    internal const string Footer =
        "Windows/Linux previews and Android NativeAOT bindings are experimental.\nRequires the .NET 10 SDK and platform build tools; run 'dotnative doctor' to check them.";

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
