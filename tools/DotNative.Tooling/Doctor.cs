using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DotNative.Tooling;

public enum CheckStatus
{
    Ok,
    Warning,
    Error,
    Skipped,
}

public sealed record DoctorCheck(
    string Area,
    string Name,
    CheckStatus Status,
    string Detail,
    string? Fix = null
);

internal sealed record DoctorOptions(
    string Dotnet = "dotnet",
    string? Xcode = null,
    string? WorkingDirectory = null,
    string? RendererDirectory = null
);

/// <summary>
/// Environment checks per platform. Errors block every build of that platform; warnings block
/// only some modes (for example .NET workloads, which hot reload does not need).
/// </summary>
internal static partial class Doctor
{
    internal static readonly Version MinimumRust = new(1, 85);
    internal const string PinnedRust = "1.94.0";
    internal const string AndroidNdk = "29.0.14206865";
    internal static readonly Version MinimumGtk = new(4, 8);

    internal static IReadOnlyList<string> HostPlatforms(IToolchainProbe probe) =>
        probe.IsMacOS ? ["mac", "ios", "android"]
        : probe.IsWindows ? ["windows", "android"]
        : probe.IsLinux ? ["linux", "android"]
        : [];

    internal static IReadOnlyList<string> Platforms(IToolchainProbe probe, string? requested) =>
        requested is null or "all" ? HostPlatforms(probe) : [requested];

    internal static IReadOnlyList<DoctorCheck> Run(
        IToolchainProbe probe,
        IReadOnlyList<string> platforms,
        DoctorOptions options
    )
    {
        var checks = new List<DoctorCheck>();
        void Guard(string area, string name, Action action)
        {
            try
            {
                action();
            }
            catch (Exception error)
            {
                checks.Add(new(area, name, CheckStatus.Error, "check failed: " + error.Message));
            }
        }
        Guard(".NET", "SDK", () => checks.AddRange(DotnetChecks(probe, options)));
        bool Prebuilt(string platform) =>
            options.RendererDirectory is { } directory
            && RustTargets(platform, RuntimeInformation.ProcessArchitecture)
                .All(target => probe.DirectoryExists(Path.Combine(directory, target)));
        var source = platforms.Where(p => !Prebuilt(p)).ToArray();
        if (source.Length > 0)
            Guard("Rust", "toolchain", () => checks.AddRange(RustChecks(probe, source)));
        else
            checks.Add(
                new(
                    "Rust",
                    "toolchain",
                    CheckStatus.Skipped,
                    "Prebuilt renderers available. Static desktop plugins require Cargo."
                )
            );
        var apple = platforms.Where(p => p is "mac" or "ios").ToArray();
        if (apple.Length > 0)
            Guard("Xcode", "Xcode", () => checks.AddRange(XcodeChecks(probe, apple, options)));
        foreach (var platform in platforms)
            Guard(
                AreaName(platform),
                "platform",
                () =>
                    checks.AddRange(
                        platform switch
                        {
                            "mac" => AppleWorkloadChecks(probe, "mac", options),
                            "ios" =>
                            [
                                .. SimulatorChecks(probe),
                                .. AppleWorkloadChecks(probe, "ios", options),
                            ],
                            "android" => AndroidChecks(probe, options),
                            "windows" => WindowsChecks(probe),
                            "linux" => LinuxChecks(probe, Prebuilt(platform)),
                            _ => [],
                        }
                    )
            );
        return checks;
    }

    internal static int ExitCode(IReadOnlyList<DoctorCheck> checks) =>
        checks.Any(c => c.Status == CheckStatus.Error) ? 1 : 0;

    internal static string AreaName(string platform) =>
        platform switch
        {
            "mac" => "macOS",
            "ios" => "iOS",
            "android" => "Android",
            "windows" => "Windows",
            "linux" => "Linux",
            _ => platform,
        };

    // ---- .NET ----

    private static IEnumerable<DoctorCheck> DotnetChecks(
        IToolchainProbe probe,
        DoctorOptions options
    )
    {
        var sdks = probe.Run(options.Dotnet, "--list-sdks");
        if (sdks is null)
        {
            yield return new(
                ".NET",
                "SDK",
                CheckStatus.Error,
                $"'{options.Dotnet}' was not found",
                "Install the .NET 10 SDK: https://dotnet.microsoft.com/download/dotnet/10.0"
            );
            yield break;
        }
        var versions = Regex
            .Matches(sdks.Output, @"^(?<v>\d+\.\d+\.\d+\S*)\s", RegexOptions.Multiline)
            .Select(m => m.Groups["v"].Value)
            .ToList();
        var active = AppleToolchains.ActiveSdkVersion(probe, options.Dotnet);
        var hasTen = versions.Any(v => v.StartsWith("10.", StringComparison.Ordinal));
        yield return new(
            ".NET",
            "SDK",
            hasTen ? CheckStatus.Ok : CheckStatus.Error,
            versions.Count == 0
                ? "no SDKs installed"
                : $"{(active is null ? "" : $"active {active}; ")}installed {string.Join(", ", versions)}",
            hasTen
                ? null
                : "Install the .NET 10 SDK: https://dotnet.microsoft.com/download/dotnet/10.0"
        );

        var globalJson = FindUp(probe, options.WorkingDirectory, "global.json");
        if (globalJson is null)
            yield break;
        var text = probe.ReadText(globalJson) ?? "";
        string? requested = null,
            rollForward = null,
            invalid = null;
        try
        {
            using var document = JsonDocument.Parse(
                text,
                new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true,
                }
            );
            if (document.RootElement.TryGetProperty("sdk", out var sdk))
            {
                requested = sdk.TryGetProperty("version", out var v) ? v.GetString() : null;
                rollForward = sdk.TryGetProperty("rollForward", out var r) ? r.GetString() : null;
            }
        }
        catch (JsonException error)
        {
            invalid = error.Message;
        }
        if (invalid is not null)
        {
            yield return new(
                ".NET",
                "global.json",
                CheckStatus.Error,
                $"{globalJson}: {invalid}",
                "Fix the JSON syntax."
            );
            yield break;
        }
        var detail =
            $"{globalJson}: sdk {requested ?? "(any)"}"
            + (rollForward is null ? "" : $", rollForward {rollForward}");
        yield return active is null
            ? new(
                ".NET",
                "global.json",
                CheckStatus.Error,
                detail + " - no installed SDK satisfies it",
                $"Install SDK {requested} (https://dotnet.microsoft.com/download) or relax global.json."
            )
            : new(".NET", "global.json", CheckStatus.Ok, detail + $" -> {active}");
    }

    private static string? FindUp(IToolchainProbe probe, string? start, string file)
    {
        for (
            var directory = start;
            directory is not null;
            directory = Path.GetDirectoryName(directory)
        )
        {
            var candidate = Path.Combine(directory, file);
            if (probe.FileExists(candidate))
                return candidate;
        }
        return null;
    }

    // Never execute a diagnostic's free-form Fix string. Only allow known tool arguments.
    internal static IEnumerable<(string Tool, string[] Args)> Repairs(
        IToolchainProbe probe,
        IReadOnlyList<DoctorCheck> checks,
        DoctorOptions options
    )
    {
        foreach (var check in checks)
        {
            if (check.Status is not (CheckStatus.Error or CheckStatus.Warning))
                continue;
            if (
                check.Name == ".NET workload"
                && check.Area is "macOS" or "iOS" or "Android"
                && (probe.Which(options.Dotnet) is not null || probe.FileExists(options.Dotnet))
            )
                yield return (
                    options.Dotnet,
                    ["workload", "install", check.Area.ToLowerInvariant()]
                );
            if (
                check is { Area: "Rust", Name: "targets", Status: CheckStatus.Error }
                && probe.Which("rustup") is { } rustup
            )
            {
                var missing = check.Detail.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
                var targets = Toolchain
                    .Platforms.SelectMany(p => RustTargets(p, RuntimeInformation.OSArchitecture))
                    .Intersect(missing)
                    .ToArray();
                if (targets.Length > 0)
                    yield return (rustup, ["target", "add", .. targets]);
            }
            if (
                check.Area == "Android"
                && check.Name is "NDK" or "adb"
                && check.Status == CheckStatus.Error
                && AndroidSdk(probe) is { } sdk
            )
            {
                var manager = Path.Combine(sdk, "cmdline-tools", "latest", "bin", "sdkmanager");
                if (probe.FileExists(manager))
                    yield return (
                        manager,
                        [check.Name == "NDK" ? $"ndk;{AndroidNdk}" : "platform-tools"]
                    );
            }
            if (
                check is { Area: "Android", Name: "JDK", Status: CheckStatus.Error }
                && probe.IsMacOS
                && probe.Which("brew") is { } brew
            )
                yield return (brew, ["install", "openjdk@17"]);
        }
    }

    // ---- Rust ----

    internal static IEnumerable<string> RustTargets(string platform, Architecture architecture) =>
        platform switch
        {
            "mac" => ["aarch64-apple-darwin"],
            "ios" => ["aarch64-apple-ios-sim", "aarch64-apple-ios"],
            "android" => ["aarch64-linux-android"],
            "windows" =>
            [
                architecture == Architecture.Arm64
                    ? "aarch64-pc-windows-msvc"
                    : "x86_64-pc-windows-msvc",
            ],
            "linux" =>
            [
                architecture == Architecture.Arm64
                    ? "aarch64-unknown-linux-gnu"
                    : "x86_64-unknown-linux-gnu",
            ],
            _ => [],
        };

    private static IEnumerable<DoctorCheck> RustChecks(
        IToolchainProbe probe,
        IReadOnlyList<string> platforms
    )
    {
        var rustc = probe.Run("rustc", "--version");
        var cargo = probe.Run("cargo", "--version");
        if (rustc is not { Succeeded: true } || cargo is not { Succeeded: true })
        {
            yield return new(
                "Rust",
                "rustc + cargo",
                CheckStatus.Error,
                "not found",
                $"Install Rust (https://rustup.rs), then: rustup toolchain install {PinnedRust} && rustup override set {PinnedRust}"
            );
            yield break;
        }
        var match = Regex.Match(rustc.Output, @"rustc (?<v>\d+\.\d+(\.\d+)?)");
        var version = match.Success ? Version.Parse(match.Groups["v"].Value) : null;
        var tooOld = version is not null && version < MinimumRust;
        yield return new(
            "Rust",
            "rustc + cargo",
            tooOld ? CheckStatus.Error : CheckStatus.Ok,
            rustc.Output.Trim() + (tooOld ? $" (needs {MinimumRust} or newer)" : ""),
            tooOld
                ? $"rustup toolchain install {PinnedRust} && rustup override set {PinnedRust}"
                : null
        );
        var architecture = RuntimeInformation.OSArchitecture;
        var needed = platforms.SelectMany(p => RustTargets(p, architecture)).Distinct().ToArray();
        if (needed.Length == 0)
            yield break;
        var installed = probe.Run("rustup", "target", "list", "--installed");
        if (installed is not { Succeeded: true })
        {
            yield return new(
                "Rust",
                "targets",
                CheckStatus.Warning,
                $"rustup not found; cannot verify {string.Join(", ", needed)}",
                "Use rustup-managed Rust so cross targets can be installed: https://rustup.rs"
            );
            yield break;
        }
        var have = installed
            .Output.Split(
                '\n',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
            )
            .ToHashSet();
        var missing = needed.Where(t => !have.Contains(t)).ToArray();
        yield return missing.Length == 0
            ? new("Rust", "targets", CheckStatus.Ok, string.Join(", ", needed))
            : new(
                "Rust",
                "targets",
                CheckStatus.Error,
                "missing " + string.Join(", ", missing),
                "rustup target add " + string.Join(" ", missing)
            );
    }

    // ---- Apple ----

    private static IEnumerable<DoctorCheck> XcodeChecks(
        IToolchainProbe probe,
        IReadOnlyList<string> platforms,
        DoctorOptions options
    )
    {
        if (!probe.IsMacOS)
        {
            yield return new(
                "Xcode",
                "Xcode",
                CheckStatus.Skipped,
                $"{string.Join("/", platforms)} builds require a macOS host"
            );
            yield break;
        }
        var developer = AppleToolchains.SelectedDeveloperDirectory(probe);
        var selected = AppleToolchains.SelectedXcode(probe);
        var installed = AppleToolchains.InstalledXcodes(probe);
        if (selected is null)
        {
            var onlyTools =
                developer?.Contains("CommandLineTools", StringComparison.Ordinal) == true;
            yield return new(
                "Xcode",
                "selected",
                installed.Count == 0 ? CheckStatus.Error : CheckStatus.Warning,
                developer is null ? "xcode-select has no developer directory"
                    : onlyTools ? $"only Command Line Tools are selected ({developer})"
                    : $"{developer} is not an Xcode installation",
                installed.Count == 0
                    ? "Install Xcode from the App Store or https://developer.apple.com/download/all/ and open it once."
                    : $"sudo xcode-select -s {installed[0].DeveloperDirectory}   (DotNative also finds it without this)"
            );
        }
        else
        {
            var build = probe.Run("xcodebuild", "-version");
            var usable = build is { Succeeded: true };
            yield return new(
                "Xcode",
                "selected",
                usable ? CheckStatus.Ok : CheckStatus.Error,
                selected.Display
                    + (usable ? "" : $" - xcodebuild failed: {FirstLine(build?.Error)}"),
                usable ? null : "sudo xcodebuild -license accept && xcodebuild -runFirstLaunch"
            );
        }
        var others = installed
            .Where(x => selected is null || !AppleToolchains.SamePath(x.AppPath, selected.AppPath))
            .ToArray();
        if (others.Length > 0)
            yield return new(
                "Xcode",
                "also installed",
                CheckStatus.Ok,
                string.Join(
                    "; ",
                    others.Select(x => $"Xcode {AppleToolchains.Short(x.Version)} at {x.AppPath}")
                )
            );
        var tools = probe.Run("xcrun", "--find", "clang");
        yield return tools is { Succeeded: true }
            ? new("Xcode", "command-line tools", CheckStatus.Ok, tools.Output.Trim())
            : new(
                "Xcode",
                "command-line tools",
                CheckStatus.Error,
                "xcrun cannot find clang",
                "xcode-select --install   (or finish Xcode's first launch: xcodebuild -runFirstLaunch)"
            );
    }

    internal static string AppleTargetFramework(string platform) =>
        platform == "mac" ? "net10.0-macos" : "net10.0-ios";

    private static IEnumerable<DoctorCheck> AppleWorkloadChecks(
        IToolchainProbe probe,
        string platform,
        DoctorOptions options
    )
    {
        var area = AreaName(platform);
        if (!probe.IsMacOS)
        {
            yield return new(area, "platform", CheckStatus.Skipped, "requires a macOS host");
            yield break;
        }
        AppleWorkloadPack? pack = null;
        string? missing = null;
        try
        {
            pack = AppleToolchains.FindPack(probe, options.Dotnet, AppleTargetFramework(platform));
        }
        catch (ToolchainException error)
        {
            missing = error.Message;
        }
        if (pack is null)
        {
            var lines = missing!.Split('\n');
            yield return new(
                area,
                ".NET workload",
                CheckStatus.Warning,
                lines[0] + " Needed for --bindings and publish; hot reload works without it.",
                string.Join("\n", lines.Skip(1).Select(l => l.Trim()).Where(l => l.Length > 0))
            );
            yield break;
        }
        yield return new(
            area,
            ".NET workload",
            CheckStatus.Ok,
            $"{pack.PackName} {pack.PackVersion}, built for Xcode {AppleToolchains.Short(pack.RequiredXcode)}"
        );
        XcodeInstall? chosen = null;
        string? overrideError = null;
        if (options.Xcode is not null)
        {
            try
            {
                chosen = AppleToolchains.ReadXcodeOrThrow(probe, options.Xcode, "--xcode");
            }
            catch (ToolchainException error)
            {
                overrideError = error.Message;
            }
        }
        if (overrideError is not null)
        {
            yield return new(area, "Xcode compatibility", CheckStatus.Error, overrideError);
            yield break;
        }
        AppleToolchain? toolchain = null;
        string? incompatible = null;
        try
        {
            toolchain = XcodePolicy.Choose(
                pack,
                AppleToolchains.InstalledXcodes(probe),
                AppleToolchains.SelectedXcode(probe),
                new XcodeOptions(chosen, chosen is null ? null : "--xcode")
            );
        }
        catch (ToolchainException error)
        {
            incompatible = error.Message;
        }
        if (toolchain is null)
        {
            var lines = incompatible!.Split('\n');
            yield return new(
                area,
                "Xcode compatibility",
                CheckStatus.Error,
                lines[0],
                string.Join("\n", lines.Skip(1).Select(l => l.Trim()))
            );
            yield break;
        }
        var via = toolchain.Redirected ? " (selected for builds via DEVELOPER_DIR)" : "";
        if (toolchain.Match == XcodeMatch.Exact)
            yield return new(
                area,
                "Xcode compatibility",
                CheckStatus.Ok,
                $"Xcode {AppleToolchains.Short(toolchain.Xcode.Version)} matches{via}"
            );
        else
            yield return new(
                area,
                "Xcode compatibility",
                CheckStatus.Warning,
                $"workload built for Xcode {AppleToolchains.Short(pack.RequiredXcode)}; builds use Xcode {AppleToolchains.Short(toolchain.Xcode.Version)} with ValidateXcodeVersion=false{via}. Release publishing requires an exact match.",
                $"Install Xcode {AppleToolchains.Short(pack.RequiredXcode)} from {XcodePolicy.Downloads} (DotNative selects it automatically), or {pack.CommandPrefix}dotnet workload update when a workload for your Xcode ships."
            );
    }

    private static IEnumerable<DoctorCheck> SimulatorChecks(IToolchainProbe probe)
    {
        if (!probe.IsMacOS)
            yield break;
        var runtimes = probe.Run("xcrun", "simctl", "list", "runtimes", "available", "-j");
        var iosRuntimes = new List<string>();
        if (runtimes is { Succeeded: true })
        {
            using var document = JsonDocument.Parse(runtimes.Output);
            foreach (var runtime in document.RootElement.GetProperty("runtimes").EnumerateArray())
                if (
                    runtime.TryGetProperty("platform", out var platform)
                        ? platform.GetString() == "iOS"
                        : runtime
                            .GetProperty("name")
                            .GetString()
                            ?.StartsWith("iOS", StringComparison.Ordinal) == true
                )
                    iosRuntimes.Add(runtime.GetProperty("name").GetString() ?? "iOS");
        }
        yield return iosRuntimes.Count > 0
            ? new("iOS", "simulator runtime", CheckStatus.Ok, string.Join(", ", iosRuntimes))
            : new(
                "iOS",
                "simulator runtime",
                CheckStatus.Warning,
                "no iOS simulator runtime installed",
                "xcodebuild -downloadPlatform iOS"
            );
        var devices = probe.Run("xcrun", "simctl", "list", "devices", "available", "-j");
        if (devices is not { Succeeded: true })
            yield break;
        int total = 0,
            booted = 0;
        using (var document = JsonDocument.Parse(devices.Output))
            foreach (var runtime in document.RootElement.GetProperty("devices").EnumerateObject())
            {
                if (!runtime.Name.Contains(".iOS-", StringComparison.Ordinal))
                    continue;
                foreach (var device in runtime.Value.EnumerateArray())
                {
                    total++;
                    if (
                        device.TryGetProperty("state", out var state)
                        && state.GetString() == "Booted"
                    )
                        booted++;
                }
            }
        yield return total > 0
            ? new("iOS", "simulators", CheckStatus.Ok, $"{total} available, {booted} booted")
            : new(
                "iOS",
                "simulators",
                CheckStatus.Warning,
                "no iOS simulators",
                "Create one in Xcode > Window > Devices and Simulators, or: xcrun simctl create \"iPhone\" \"iPhone 16\""
            );
    }

    // ---- Android ----

    internal static string? AndroidSdk(IToolchainProbe probe)
    {
        var home = probe.Environment("HOME") ?? probe.Environment("USERPROFILE") ?? "";
        var candidates = new[]
        {
            probe.Environment("ANDROID_HOME"),
            probe.Environment("ANDROID_SDK_ROOT"),
            probe.IsMacOS ? Path.Combine(home, "Library/Android/sdk")
            : probe.IsWindows
                ? Path.Combine(probe.Environment("LOCALAPPDATA") ?? home, "Android", "Sdk")
            : Path.Combine(home, "Android/Sdk"),
        };
        return candidates.FirstOrDefault(c => c is not null && probe.DirectoryExists(c));
    }

    private static IEnumerable<DoctorCheck> AndroidChecks(
        IToolchainProbe probe,
        DoctorOptions options
    )
    {
        var sdk = AndroidSdk(probe);
        if (sdk is null)
        {
            yield return new(
                "Android",
                "SDK",
                CheckStatus.Error,
                "not found (ANDROID_HOME unset and no default SDK directory)",
                "Install Android Studio or the command-line tools, then export ANDROID_HOME=<sdk path>"
            );
        }
        else
        {
            yield return new("Android", "SDK", CheckStatus.Ok, sdk);
            var ndkHome = probe.Environment("ANDROID_NDK_HOME");
            var expected = Path.Combine(sdk, "ndk", AndroidNdk);
            if (ndkHome is not null && probe.DirectoryExists(ndkHome))
                yield return new("Android", "NDK", CheckStatus.Ok, $"{ndkHome} (ANDROID_NDK_HOME)");
            else if (probe.DirectoryExists(expected))
                yield return new("Android", "NDK", CheckStatus.Ok, $"{AndroidNdk} at {expected}");
            else
            {
                var others = probe
                    .Directories(Path.Combine(sdk, "ndk"))
                    .Select(Path.GetFileName)
                    .ToArray();
                yield return new(
                    "Android",
                    "NDK",
                    CheckStatus.Error,
                    $"NDK {AndroidNdk} not installed"
                        + (
                            others.Length > 0
                                ? $" (found {string.Join(", ", others)}; set ANDROID_NDK_HOME to use one)"
                                : ""
                        ),
                    $"\"{Path.Combine(sdk, "cmdline-tools", "latest", "bin", "sdkmanager")}\" \"ndk;{AndroidNdk}\""
                );
            }
            var adb = Path.Combine(sdk, "platform-tools", probe.IsWindows ? "adb.exe" : "adb");
            if (!probe.FileExists(adb))
                yield return new(
                    "Android",
                    "adb",
                    CheckStatus.Error,
                    "platform-tools not installed",
                    $"\"{Path.Combine(sdk, "cmdline-tools", "latest", "bin", "sdkmanager")}\" platform-tools"
                );
            else
            {
                var devices = probe.Run(adb, "devices");
                var lines = devices is { Succeeded: true }
                    ? devices
                        .Output.Split(
                            '\n',
                            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
                        )
                        .Skip(1)
                        .Where(l => l.Contains('\t'))
                        .ToArray()
                    : [];
                var ready = lines.Count(l => l.EndsWith("\tdevice", StringComparison.Ordinal));
                var unauthorized = lines.Count(l =>
                    l.EndsWith("\tunauthorized", StringComparison.Ordinal)
                );
                yield return ready > 0
                    ? new(
                        "Android",
                        "devices",
                        CheckStatus.Ok,
                        $"{ready} ready"
                            + (unauthorized > 0 ? $", {unauthorized} unauthorized" : "")
                    )
                    : new(
                        "Android",
                        "devices",
                        CheckStatus.Warning,
                        unauthorized > 0
                            ? $"{unauthorized} unauthorized (accept the USB debugging prompt)"
                            : "no devices or emulators connected",
                        "Start an ARM64 emulator (emulator -avd <name>) or connect a device; needed to run, not to build."
                    );
            }
        }
        yield return JavaCheck(probe);
        yield return AndroidWorkloadCheck(probe, options);
    }

    private static DoctorCheck JavaCheck(IToolchainProbe probe)
    {
        var javaHome = probe.Environment("JAVA_HOME");
        if (
            javaHome is null
            && probe.IsMacOS
            && probe.DirectoryExists("/opt/homebrew/opt/openjdk@17")
        )
            javaHome = "/opt/homebrew/opt/openjdk@17";
        var java = javaHome is null
            ? "java"
            : Path.Combine(javaHome, "bin", probe.IsWindows ? "java.exe" : "java");
        var result = probe.Run(java, "-version");
        var match = result is null
            ? Match.Empty
            : Regex.Match(result.Error + result.Output, "version \"(?<v>\\d+)");
        if (!match.Success)
            return new(
                "Android",
                "JDK",
                CheckStatus.Error,
                javaHome is null
                    ? "java not found and JAVA_HOME unset"
                    : $"JAVA_HOME={javaHome} has no working java",
                probe.IsMacOS
                    ? "brew install openjdk@17 && export JAVA_HOME=/opt/homebrew/opt/openjdk@17"
                    : "Install JDK 17 and set JAVA_HOME"
            );
        var major = int.Parse(match.Groups["v"].Value);
        return major >= 17
            ? new(
                "Android",
                "JDK",
                CheckStatus.Ok,
                $"Java {major}" + (javaHome is null ? " (PATH)" : $" ({javaHome})")
            )
            : new(
                "Android",
                "JDK",
                CheckStatus.Error,
                $"Java {major} is too old; Gradle needs 17+",
                "Install JDK 17 and set JAVA_HOME"
            );
    }

    private static DoctorCheck AndroidWorkloadCheck(IToolchainProbe probe, DoctorOptions options)
    {
        var root = AppleToolchains.DotnetRoot(probe, options.Dotnet);
        if (root is null)
            return new("Android", ".NET workload", CheckStatus.Warning, ".NET SDK not found");
        var installed = AppleToolchains.WorkloadInstalled(probe, options.Dotnet, root, "android");
        return installed == true
            ? new("Android", ".NET workload", CheckStatus.Ok, "android")
            : new(
                "Android",
                ".NET workload",
                CheckStatus.Warning,
                (
                    installed is null
                        ? "could not determine whether 'android' is installed"
                        : "'android' is not installed"
                ) + "; needed for --bindings and publish, not for hot reload",
                $"{AppleToolchains.WorkloadCommandPrefix(probe, root)}dotnet workload install android"
            );
    }

    // ---- Windows / Linux ----

    private static IEnumerable<DoctorCheck> WindowsChecks(IToolchainProbe probe)
    {
        if (!probe.IsWindows)
        {
            yield return new("Windows", "platform", CheckStatus.Skipped, "requires a Windows host");
            yield break;
        }
        var programFiles = probe.Environment("ProgramFiles(x86)") ?? @"C:\Program Files (x86)";
        var vswhere = Path.Combine(
            programFiles,
            "Microsoft Visual Studio",
            "Installer",
            "vswhere.exe"
        );
        var vs = probe.FileExists(vswhere)
            ? probe.Run(
                vswhere,
                "-latest",
                "-products",
                "*",
                "-requires",
                "Microsoft.VisualStudio.Component.VC.Tools.x86.x64",
                "-property",
                "installationPath"
            )
            : null;
        yield return vs is { Succeeded: true } && vs.Output.Trim().Length > 0
            ? new("Windows", "MSVC", CheckStatus.Ok, vs.Output.Trim())
            : new(
                "Windows",
                "MSVC",
                CheckStatus.Error,
                "Visual Studio C++ build tools not found",
                "Install Visual Studio 2022 Build Tools with 'Desktop development with C++' (MSVC + Windows SDK)"
            );
        var kits = Path.Combine(programFiles, "Windows Kits", "10", "Include");
        var sdks = probe
            .Directories(kits, "10.*")
            .Select(Path.GetFileName)
            .OrderDescending()
            .ToArray();
        yield return sdks.Length > 0
            ? new("Windows", "Windows SDK", CheckStatus.Ok, sdks[0]!)
            : new(
                "Windows",
                "Windows SDK",
                CheckStatus.Error,
                "not found",
                "Add a Windows 10/11 SDK in the Visual Studio Installer"
            );
        var nuget =
            probe.Environment("NUGET_PACKAGES")
            ?? Path.Combine(probe.Environment("USERPROFILE") ?? "", ".nuget", "packages");
        var appSdk = probe
            .Directories(Path.Combine(nuget, "microsoft.windowsappsdk"))
            .Select(Path.GetFileName)
            .ToArray();
        yield return new(
            "Windows",
            "Windows App SDK",
            CheckStatus.Ok,
            appSdk.Length > 0
                ? $"NuGet cache: {string.Join(", ", appSdk)}"
                : "restored from NuGet on first build"
        );
    }

    private static IEnumerable<DoctorCheck> LinuxChecks(IToolchainProbe probe, bool prebuilt)
    {
        if (!probe.IsLinux)
        {
            yield return new("Linux", "platform", CheckStatus.Skipped, "requires a Linux host");
            yield break;
        }
        const string packages =
            "sudo apt-get install -y build-essential pkg-config libgtk-4-dev clang zlib1g-dev";
        var required = prebuilt ? CheckStatus.Warning : CheckStatus.Error;
        var gtk = probe.Run("pkg-config", "--modversion", "gtk4");
        if (gtk is null)
            yield return new(
                "Linux",
                "GTK 4",
                required,
                "pkg-config missing (source builds)",
                packages
            );
        else if (!gtk.Succeeded || !Version.TryParse(gtk.Output.Trim(), out var version))
            yield return new(
                "Linux",
                "GTK 4",
                required,
                "GTK development files missing (source builds)",
                packages
            );
        else
            yield return version >= MinimumGtk
                ? new("Linux", "GTK 4", CheckStatus.Ok, version.ToString())
                : new(
                    "Linux",
                    "GTK 4",
                    CheckStatus.Error,
                    $"{version} is older than {MinimumGtk}",
                    "Upgrade to a distribution with GTK 4.8+"
                );
        yield return probe.Run("clang", "--version") is { Succeeded: true } clang
            ? new("Linux", "clang", CheckStatus.Ok, FirstLine(clang.Output))
            : new("Linux", "clang", required, "not found (NativeAOT links with clang)", packages);
        if (probe.Environment("DISPLAY") is null && probe.Environment("WAYLAND_DISPLAY") is null)
            yield return new(
                "Linux",
                "display",
                CheckStatus.Warning,
                "no DISPLAY/WAYLAND_DISPLAY; builds work, running needs a graphical session"
            );
    }

    private static string FirstLine(string? text) =>
        (text ?? "").Split('\n', StringSplitOptions.TrimEntries).FirstOrDefault(l => l.Length > 0)
        ?? "";

    // ---- Output ----

    internal static string FormatText(
        IReadOnlyList<DoctorCheck> checks,
        IReadOnlyList<string> platforms,
        bool unicode = true,
        bool color = false
    )
    {
        string Paint(string text, string code) => color ? $"\u001b[{code}m{text}\u001b[0m" : text;
        string Symbol(CheckStatus status) =>
            status switch
            {
                CheckStatus.Ok => Paint(unicode ? "✓" : "[ok]", "32"),
                CheckStatus.Warning => Paint(unicode ? "!" : "[!]", "33"),
                CheckStatus.Error => Paint(unicode ? "✗" : "[x]", "31"),
                _ => Paint(unicode ? "–" : "[-]", "90"),
            };
        var text = new StringBuilder();
        text.AppendLine(
            $"DotNative doctor: {(platforms.Count == 0 ? "no platforms" : string.Join(", ", platforms))} ({RuntimeInformation.OSDescription.Split(' ')[0]} {RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()})"
        );
        var width = checks.Count == 0 ? 0 : checks.Max(c => c.Name.Length) + 2;
        foreach (var area in checks.GroupBy(c => c.Area))
        {
            text.AppendLine().AppendLine(area.Key);
            foreach (var check in area)
            {
                text.AppendLine(
                    $"  {Symbol(check.Status)} {check.Name.PadRight(width)}{check.Detail}"
                );
                if (
                    check.Fix is { Length: > 0 } fix
                    && check.Status is CheckStatus.Error or CheckStatus.Warning
                )
                {
                    var lines = fix.Split('\n');
                    text.AppendLine($"    {(unicode ? "→" : "->")} {lines[0]}");
                    foreach (var line in lines.Skip(1))
                        text.AppendLine($"      {line}");
                }
            }
        }
        var errors = checks.Count(c => c.Status == CheckStatus.Error);
        var warnings = checks.Count(c => c.Status == CheckStatus.Warning);
        text.AppendLine()
            .AppendLine(
                errors == 0 && warnings == 0 ? Paint("No issues found.", "32")
                : errors == 0 ? Paint($"No blocking issues; {Plural(warnings, "warning")}.", "33")
                : Paint($"{Plural(errors, "blocking issue")}, {Plural(warnings, "warning")}.", "31")
            );
        return text.ToString();
    }

    private static string Plural(int count, string noun) =>
        $"{count} {noun}{(count == 1 ? "" : "s")}";

    internal static string FormatJson(
        IReadOnlyList<DoctorCheck> checks,
        IReadOnlyList<string> platforms
    )
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteStartArray("platforms");
            foreach (var platform in platforms)
                json.WriteStringValue(platform);
            json.WriteEndArray();
            json.WriteBoolean("ok", ExitCode(checks) == 0);
            json.WriteNumber("errors", checks.Count(c => c.Status == CheckStatus.Error));
            json.WriteNumber("warnings", checks.Count(c => c.Status == CheckStatus.Warning));
            json.WriteStartArray("checks");
            foreach (var check in checks)
            {
                json.WriteStartObject();
                json.WriteString("area", check.Area);
                json.WriteString("name", check.Name);
                json.WriteString("status", check.Status.ToString().ToLowerInvariant());
                json.WriteString("detail", check.Detail);
                if (check.Fix is null)
                    json.WriteNull("fix");
                else
                    json.WriteString("fix", check.Fix);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray()) + Environment.NewLine;
    }
}
