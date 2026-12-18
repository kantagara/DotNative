using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace DotNative.Tooling;

internal sealed record XcodeInstall(string AppPath, Version Version, string? Build = null)
{
    internal string DeveloperDirectory => Path.Combine(AppPath, "Contents", "Developer");
    internal Version MajorMinor => new(Version.Major, Math.Max(0, Version.Minor));
    internal string Display =>
        $"Xcode {AppleToolchains.Short(Version)}{(Build is null ? "" : $" ({Build})")} at {AppPath}";
}

/// <summary>The .NET Apple SDK pack a build will use and the Xcode it was built against.</summary>
internal sealed record AppleWorkloadPack(
    string Platform,
    string PackName,
    string PackVersion,
    string Directory,
    Version RequiredXcode,
    string CommandPrefix = ""
)
{
    internal string Workload => AppleToolchains.Workload(Platform);
    internal string Description =>
        $".NET for {AppleToolchains.DisplayName(Platform)} {PackVersion}";
}

internal enum XcodeMatch
{
    Exact,
    Newer,
    Unvalidated,
}

/// <summary>A toolchain problem with an actionable fix; printed without a stack trace.</summary>
internal sealed class ToolchainException(string message) : InvalidOperationException(message);

/// <summary>How the user constrained Xcode selection, and where each choice came from.</summary>
internal sealed record XcodeOptions(
    XcodeInstall? Override = null,
    string? OverrideSource = null,
    bool Strict = false,
    string? StrictSource = null,
    bool ValidationDisabled = false
);

internal sealed record AppleToolchain(
    AppleWorkloadPack Pack,
    XcodeInstall Xcode,
    XcodeInstall? Selected,
    XcodeMatch Match,
    string? Warning
)
{
    /// <summary>True when the build uses a different Xcode than xcode-select/DEVELOPER_DIR.</summary>
    internal bool Redirected =>
        Selected is null || !AppleToolchains.SamePath(Selected.AppPath, Xcode.AppPath);

    /// <summary>Child-process environment. Scoped to this CLI's builds; xcode-select is untouched.</summary>
    internal IReadOnlyDictionary<string, string> Environment =>
        Redirected
            ? new Dictionary<string, string>
            {
                ["DEVELOPER_DIR"] = Xcode.DeveloperDirectory,
                ["MD_APPLE_SDK_ROOT"] = Xcode.AppPath,
            }
            : new Dictionary<string, string>();

    internal IReadOnlyList<string> MSBuildArguments =>
        Match == XcodeMatch.Exact ? [] : ["-p:ValidateXcodeVersion=false"];

    internal string Summary =>
        $"{Pack.Description} with Xcode {AppleToolchains.Short(Xcode.Version)}"
        + (
            Match == XcodeMatch.Exact
                ? ""
                : $" (built for {AppleToolchains.Short(Pack.RequiredXcode)})"
        )
        + (Redirected ? $" via DEVELOPER_DIR={Xcode.DeveloperDirectory}" : "");
}

internal static class XcodePolicy
{
    internal const string Downloads = "https://developer.apple.com/download/all/";

    /// <summary>
    /// Exact major.minor match wins (selected Xcode first). Otherwise a newer Xcode is used with
    /// validation disabled and a warning, unless strict. Older or missing Xcode fails.
    /// </summary>
    internal static AppleToolchain Choose(
        AppleWorkloadPack pack,
        IReadOnlyList<XcodeInstall> installed,
        XcodeInstall? selected,
        XcodeOptions options
    )
    {
        var required = new Version(pack.RequiredXcode.Major, Math.Max(0, pack.RequiredXcode.Minor));
        var requiredText = AppleToolchains.Short(required);
        if (options.Override is { } chosen)
        {
            var compare = chosen.MajorMinor.CompareTo(required);
            if (compare == 0)
                return new(pack, chosen, selected, XcodeMatch.Exact, null);
            if (options.ValidationDisabled && !options.Strict)
                return new(
                    pack,
                    chosen,
                    selected,
                    XcodeMatch.Unvalidated,
                    UnvalidatedWarning(pack, chosen)
                );
            if (compare > 0 && !options.Strict)
                return new(
                    pack,
                    chosen,
                    selected,
                    XcodeMatch.Newer,
                    NewerWarning(pack, chosen, options.OverrideSource)
                );
            throw new ToolchainException(
                $"{pack.Description} requires Xcode {requiredText}, but {options.OverrideSource ?? "--xcode"} selects {chosen.Display}."
                    + (
                        compare > 0
                            ? $" Strict Xcode validation is on ({options.StrictSource})."
                            : ""
                    )
                    + Fixes(pack, compare > 0, options.Strict)
            );
        }

        var candidates = installed
            .Concat(selected is null ? [] : [selected])
            .DistinctBy(x => Path.GetFullPath(x.AppPath).TrimEnd('/'))
            .ToList();
        bool IsSelected(XcodeInstall xcode) =>
            selected is not null && AppleToolchains.SamePath(selected.AppPath, xcode.AppPath);

        var exact = candidates
            .Where(x => x.MajorMinor == required)
            .OrderByDescending(IsSelected)
            .ThenByDescending(x => x.Version)
            .FirstOrDefault();
        if (exact is not null)
            return new(pack, exact, selected, XcodeMatch.Exact, null);

        var newer = candidates
            .Where(x => x.MajorMinor > required)
            .OrderByDescending(IsSelected)
            .ThenBy(x => x.Version) // closest newer release
            .FirstOrDefault();
        var older = candidates
            .Where(x => x.MajorMinor < required)
            .OrderByDescending(IsSelected)
            .ThenByDescending(x => x.Version)
            .FirstOrDefault();
        var found =
            candidates.Count == 0
                ? "No Xcode installation was found."
                : "Found: " + string.Join("; ", candidates.Select(x => x.Display)) + ".";

        if (newer is not null && !options.Strict)
            return new(pack, newer, selected, XcodeMatch.Newer, NewerWarning(pack, newer, null));
        if (options.ValidationDisabled && !options.Strict && (newer ?? older) is { } any)
            return new(pack, any, selected, XcodeMatch.Unvalidated, UnvalidatedWarning(pack, any));
        if (newer is not null)
            throw new ToolchainException(
                $"{pack.Description} requires Xcode {requiredText} and strict Xcode validation is on ({options.StrictSource ?? "--strict-xcode"}). {found}"
                    + Fixes(pack, newer: true, strict: true)
            );
        throw new ToolchainException(
            candidates.Count == 0
                ? $"{pack.Description} requires Xcode {requiredText}. {found} Install Xcode {requiredText} from the App Store or {Downloads}, open it once to finish setup, then retry."
                : $"{pack.Description} requires Xcode {requiredText}; the installed Xcode is older. {found}"
                    + Fixes(pack, newer: false, strict: options.Strict)
        );
    }

    private static string NewerWarning(AppleWorkloadPack pack, XcodeInstall xcode, string? source)
    {
        var required = AppleToolchains.Short(pack.RequiredXcode);
        var actual = AppleToolchains.Short(xcode.Version);
        return $"{pack.Description} was built for Xcode {required}, but {(source is null ? "the closest available" : source + " selects")} Xcode is {actual} ({xcode.AppPath}). "
            + $"Building with ValidateXcodeVersion=false; newer Xcode releases usually work, but the workload does not support this combination."
            + $"\n  To match exactly: install Xcode {required} from {Downloads} (or `xcodes install {required}`); DotNative selects it automatically for builds without changing xcode-select."
            + $"\n  Or move the workload forward when a release for Xcode {actual} ships: {pack.CommandPrefix}dotnet workload update"
            + "\n  Use --strict-xcode or <DotNativeStrictXcode>true</DotNativeStrictXcode> to fail instead.";
    }

    private static string UnvalidatedWarning(AppleWorkloadPack pack, XcodeInstall xcode) =>
        $"{pack.Description} was built for Xcode {AppleToolchains.Short(pack.RequiredXcode)}; building with {xcode.Display} because ValidateXcodeVersion=false is set in the environment.";

    private static string Fixes(AppleWorkloadPack pack, bool newer, bool strict)
    {
        var required = AppleToolchains.Short(pack.RequiredXcode);
        var lines = new List<string>
        {
            $"Install Xcode {required} from {Downloads} (or `xcodes install {required}`); DotNative uses it for builds automatically, or pass --xcode /Applications/Xcode-{required}.app.",
        };
        if (!newer)
            lines.Add(
                $"Or install a .NET {AppleToolchains.DisplayName(pack.Platform)} workload built for your Xcode: {pack.CommandPrefix}dotnet workload update"
            );
        if (newer && strict)
            lines.Add(
                "Or remove --strict-xcode / DotNativeStrictXcode to build with the newer Xcode (development builds only)."
            );
        return "\n  " + string.Join("\n  ", lines);
    }
}

/// <summary>Detects installed Xcodes, the selected Xcode and the .NET Apple workload packs.</summary>
internal static partial class AppleToolchains
{
    private static readonly ConcurrentDictionary<string, AppleToolchain> Cache = new();

    internal static string Short(Version version) =>
        version.Build > 0 ? version.ToString(3) : version.ToString(2);

    internal static string DisplayName(string platform) =>
        platform switch
        {
            "macos" => "macOS",
            "ios" => "iOS",
            "maccatalyst" => "Mac Catalyst",
            "tvos" => "tvOS",
            _ => platform,
        };

    internal static string Workload(string platform) => platform == "macos" ? "macos" : platform;

    internal static bool SamePath(string a, string b) =>
        string.Equals(
            Path.GetFullPath(a).TrimEnd('/'),
            Path.GetFullPath(b).TrimEnd('/'),
            StringComparison.Ordinal
        );

    [GeneratedRegex(
        @"^(?<net>net\d+\.\d+)-(?<platform>ios|macos|maccatalyst|tvos)(?<version>\d+(\.\d+)*)?$"
    )]
    private static partial Regex AppleTfm();

    internal static (string Net, string Platform, string? Version) ParseTargetFramework(string tfm)
    {
        var match = AppleTfm().Match(tfm);
        if (!match.Success)
            throw new ArgumentException($"Not an Apple target framework: {tfm}");
        return (
            match.Groups["net"].Value,
            match.Groups["platform"].Value,
            match.Groups["version"].Success ? match.Groups["version"].Value : null
        );
    }

    /// <summary>Full resolution for one build; memoized for the rest of this process.</summary>
    internal static AppleToolchain Resolve(
        IToolchainProbe probe,
        string dotnet,
        string targetFramework,
        XcodeOptions options
    )
    {
        var key = string.Join(
            '\0',
            dotnet,
            targetFramework,
            options.Override?.AppPath,
            options.Strict,
            options.ValidationDisabled
        );
        return Cache.GetOrAdd(
            key,
            _ =>
                XcodePolicy.Choose(
                    FindPack(probe, dotnet, targetFramework),
                    InstalledXcodes(probe),
                    SelectedXcode(probe),
                    options
                )
        );
    }

    // ---- Xcode ----

    internal static XcodeInstall? ReadXcode(IToolchainProbe probe, string appPath)
    {
        appPath = appPath.TrimEnd('/');
        // Accept .../Xcode.app/Contents/Developer as well as the bundle.
        var developerSuffix = Path.Combine("Contents", "Developer");
        if (appPath.EndsWith(developerSuffix, StringComparison.Ordinal))
            appPath = Path.GetDirectoryName(Path.GetDirectoryName(appPath)!)!;
        var plist = probe.ReadText(Path.Combine(appPath, "Contents", "version.plist"));
        if (plist is null)
            return null;
        var version = PlistString(plist, "CFBundleShortVersionString");
        if (version is null || !Version.TryParse(Normalize(version), out var parsed))
            return null;
        return new XcodeInstall(appPath, parsed, PlistString(plist, "ProductBuildVersion"));
    }

    internal static XcodeInstall ReadXcodeOrThrow(IToolchainProbe probe, string path, string source)
    {
        var full = Path.GetFullPath(
            path.StartsWith("~/", StringComparison.Ordinal)
                ? Path.Combine(probe.Environment("HOME") ?? "~", path[2..])
                : path
        );
        return ReadXcode(probe, full)
            ?? throw new ToolchainException(
                $"{source} points to '{path}', which is not an Xcode installation (expected an Xcode.app with Contents/version.plist)."
            );
    }

    /// <summary>The Xcode xcode-select (or DEVELOPER_DIR) currently selects; null for Command Line Tools only.</summary>
    internal static XcodeInstall? SelectedXcode(IToolchainProbe probe) =>
        SelectedDeveloperDirectory(probe) is { } directory ? ReadXcode(probe, directory) : null;

    internal static string? SelectedDeveloperDirectory(IToolchainProbe probe)
    {
        if (probe.Environment("DEVELOPER_DIR") is { } developer)
            return developer;
        var result = probe.Run("xcode-select", "-p");
        return result is { Succeeded: true } ? result.Output.Trim() : null;
    }

    internal static IReadOnlyList<XcodeInstall> InstalledXcodes(IToolchainProbe probe)
    {
        var paths = new List<string>();
        if (
            probe.Run("mdfind", "kMDItemCFBundleIdentifier == 'com.apple.dt.Xcode'") is
            { Succeeded: true } spotlight
        )
            paths.AddRange(
                spotlight.Output.Split(
                    '\n',
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
                )
            );
        // Spotlight may be disabled or still indexing.
        foreach (
            var root in new[]
            {
                "/Applications",
                Path.Combine(probe.Environment("HOME") ?? "/var/empty", "Applications"),
            }
        )
            paths.AddRange(probe.Directories(root, "Xcode*.app"));
        return paths
            .Where(p => p.EndsWith(".app", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .Select(p => ReadXcode(probe, p))
            .OfType<XcodeInstall>()
            .DistinctBy(x => x.AppPath)
            .OrderByDescending(x => x.Version)
            .ToList();
    }

    // ---- .NET SDK and workloads ----

    /// <summary>Directory containing the dotnet host (symlinks resolved), or null.</summary>
    internal static string? DotnetRoot(IToolchainProbe probe, string dotnet)
    {
        string? host = Path.IsPathRooted(dotnet) ? dotnet : probe.Which(dotnet);
        if (host is not null)
        {
            try
            {
                host =
                    new FileInfo(host).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? host;
            }
            catch (IOException) { }
            return Path.GetDirectoryName(host);
        }
        if (probe.Environment("DOTNET_ROOT") is { } root)
            return root;
        // "10.0.300 [/usr/local/share/dotnet/sdk]"
        var sdks = probe.Run(dotnet, "--list-sdks");
        var match = sdks is { Succeeded: true }
            ? Regex.Match(sdks.Output, @"\[(?<path>[^\]]+)\]")
            : Match.Empty;
        return match.Success
            ? Path.GetDirectoryName(match.Groups["path"].Value.TrimEnd('/'))
            : null;
    }

    /// <summary>The active SDK's workload feature band, e.g. 10.0.300 for SDK 10.0.302.</summary>
    internal static string? FeatureBand(string sdkVersion)
    {
        var match = Regex.Match(
            sdkVersion.Trim(),
            @"^(?<major>\d+)\.(?<minor>\d+)\.(?<patch>\d+)(?<pre>-[A-Za-z]+\.\d+)?"
        );
        if (!match.Success)
            return null;
        var patch = int.Parse(match.Groups["patch"].Value) / 100 * 100;
        return $"{match.Groups["major"].Value}.{match.Groups["minor"].Value}.{patch}{match.Groups["pre"].Value}";
    }

    internal static string? ActiveSdkVersion(IToolchainProbe probe, string dotnet) =>
        probe.Run(dotnet, "--version") is { Succeeded: true } result ? result.Output.Trim() : null;

    /// <summary>
    /// Whether a workload is installed for the active SDK band. Uses install metadata (fast,
    /// exact) and falls back to `dotnet workload list` for layouts it does not recognize.
    /// </summary>
    internal static bool? WorkloadInstalled(
        IToolchainProbe probe,
        string dotnet,
        string root,
        string workload
    )
    {
        var band = ActiveSdkVersion(probe, dotnet) is { } version ? FeatureBand(version) : null;
        if (band is not null)
        {
            foreach (var metadata in WorkloadMetadataRoots(probe, root, band))
            {
                var installed = Path.Combine(metadata, band, "InstalledWorkloads");
                if (probe.DirectoryExists(installed))
                    return probe.FileExists(Path.Combine(installed, workload));
            }
        }
        var list = probe.Run(dotnet, "workload", "list");
        if (list is not { Succeeded: true })
            return null;
        return Regex.IsMatch(
            list.Output,
            $@"^\s*{Regex.Escape(workload)}\s",
            RegexOptions.Multiline
        );
    }

    private static IEnumerable<string> WorkloadMetadataRoots(
        IToolchainProbe probe,
        string root,
        string band
    )
    {
        var shared = Path.Combine(root, "metadata", "workloads");
        // User-local workload installs (SDK in a non-writable location with userlocal opt-in).
        if (
            probe.FileExists(Path.Combine(shared, band, "userlocal"))
            && UserDotnet(probe) is { } user
        )
            yield return Path.Combine(user, "metadata", "workloads");
        yield return shared;
    }

    private static string? UserDotnet(IToolchainProbe probe) =>
        (probe.Environment("DOTNET_CLI_HOME") ?? probe.Environment("HOME")) is { } home
            ? Path.Combine(home, ".dotnet")
            : null;

    internal static IEnumerable<string> PackRoots(IToolchainProbe probe, string root)
    {
        yield return Path.Combine(root, "packs");
        if (UserDotnet(probe) is { } user && !SamePath(user, root))
            yield return Path.Combine(user, "packs");
    }

    /// <summary>Command prefix for workload changes: sudo when the SDK directory is not user-writable.</summary>
    internal static string WorkloadCommandPrefix(IToolchainProbe probe, string root) =>
        !probe.IsWindows && !probe.IsWritable(root) ? "sudo " : "";

    internal static AppleWorkloadPack FindPack(
        IToolchainProbe probe,
        string dotnet,
        string targetFramework
    )
    {
        var (net, platform, version) = ParseTargetFramework(targetFramework);
        var name = DisplayName(platform);
        var root =
            DotnetRoot(probe, dotnet)
            ?? throw new ToolchainException(
                $"The .NET SDK was not found ('{dotnet}'). Install the .NET 10 SDK from https://dotnet.microsoft.com/download or pass --dotnet <path>."
            );
        var prefix = WorkloadCommandPrefix(probe, root);
        var packPrefix = $"Microsoft.{name.Replace(" ", "")}.Sdk.{net}_";
        var packs = PackRoots(probe, root)
            .SelectMany(packRoot => probe.Directories(packRoot, packPrefix + "*"))
            .Select(directory =>
                (Directory: directory, Tpv: Path.GetFileName(directory)[packPrefix.Length..])
            )
            .Where(pack => version is null || pack.Tpv == version)
            .SelectMany(pack =>
                probe.Directories(pack.Directory).Select(v => (Pack: pack, VersionDirectory: v))
            )
            .Select(candidate => new
            {
                candidate.Pack.Tpv,
                PackName = Path.GetFileName(candidate.Pack.Directory),
                PackVersion = Path.GetFileName(candidate.VersionDirectory),
                candidate.VersionDirectory,
            })
            // Unversioned TFMs use the workload's default pack: prefer stable releases.
            .OrderBy(pack => pack.PackVersion.Contains('-'))
            .ThenByDescending(pack => ParseLoose(pack.PackVersion))
            .ToList();
        var workloadInstalled = WorkloadInstalled(probe, dotnet, root, Workload(platform));
        if (packs.Count == 0 || workloadInstalled == false)
            throw new ToolchainException(
                MissingWorkload(
                    probe,
                    platform,
                    targetFramework,
                    root,
                    prefix,
                    workloadInstalled == false
                )
            );
        var chosen = packs[0];
        var required =
            RequiredXcode(probe, chosen.VersionDirectory, name)
            ?? throw new ToolchainException(
                $"Could not read the Xcode requirement of {chosen.PackName} {chosen.PackVersion} ({chosen.VersionDirectory}). Repair it with: {prefix}dotnet workload repair"
            );
        return new AppleWorkloadPack(
            platform,
            chosen.PackName,
            chosen.PackVersion,
            chosen.VersionDirectory,
            required,
            prefix
        );
    }

    private static string MissingWorkload(
        IToolchainProbe probe,
        string platform,
        string tfm,
        string root,
        string prefix,
        bool workloadMissing
    )
    {
        var workload = Workload(platform);
        var name = DisplayName(platform);
        var headline = workloadMissing
            ? $"The .NET {name} workload ('{workload}') is not installed for the active .NET SDK ({root})."
            : $"No .NET {name} SDK pack for {tfm} is installed under {root}/packs (the '{workload}' workload must provide it).";
        var why = prefix.Length > 0 ? $" (sudo: {root} is not writable by you)" : "";
        return headline
            + $"\n  Install it: {prefix}dotnet workload install {workload}{why}"
            + (
                workloadMissing
                    ? ""
                    : $"\n  If it is installed, update it: {prefix}dotnet workload update"
            )
            + (
                prefix.Length > 0
                    ? "\n  Without admin rights, use a user-owned SDK and pass it with --dotnet:"
                        + "\n    curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 10.0 --install-dir ~/.dotnet"
                        + $"\n    ~/.dotnet/dotnet workload install {workload}"
                        + $"\n    dotnative run {(platform == "macos" ? "mac" : platform)} --bindings --dotnet ~/.dotnet/dotnet ..."
                    : ""
            )
            + "\n  Then run 'dotnative doctor' to verify.";
    }

    internal static Version? RequiredXcode(
        IToolchainProbe probe,
        string packVersionDirectory,
        string displayName
    )
    {
        var props = probe.ReadText(
            Path.Combine(
                packVersionDirectory,
                "targets",
                $"Microsoft.{displayName.Replace(" ", "")}.Sdk.Versions.props"
            )
        );
        if (props is not null)
            foreach (
                var property in new[] { "_RecommendedXcodeVersion", "RecommendedXcodeVersion" }
            )
            {
                var match = Regex.Match(
                    props,
                    $@"<{property}>\s*(?<v>\d+(\.\d+)+)\s*</{property}>"
                );
                if (
                    match.Success
                    && Version.TryParse(Normalize(match.Groups["v"].Value), out var version)
                )
                    return version;
            }
        var plist = probe.ReadText(Path.Combine(packVersionDirectory, "Versions.plist"));
        return
            plist is not null
            && PlistString(plist, "RecommendedXcodeVersion") is { } value
            && Version.TryParse(Normalize(value), out var fromPlist)
            ? fromPlist
            : null;
    }

    internal static string? PlistString(string plist, string key)
    {
        var match = Regex.Match(
            plist,
            $@"<key>{Regex.Escape(key)}</key>\s*<string>(?<v>[^<]*)</string>"
        );
        return match.Success ? match.Groups["v"].Value.Trim() : null;
    }

    private static string Normalize(string version) =>
        version.Contains('.') ? version : version + ".0";

    private static Version ParseLoose(string version)
    {
        var numeric = Regex.Match(version, @"^\d+(\.\d+){0,3}").Value;
        return Version.TryParse(Normalize(numeric), out var parsed) ? parsed : new Version(0, 0);
    }
}
