using System.Text.Json;

internal static partial class Preview
{
    /// <summary>
    /// Environment added to every child process this run starts (e.g. DEVELOPER_DIR for a
    /// matching Xcode). It never leaves this CLI process tree; xcode-select is not modified.
    /// </summary>
    private static readonly Dictionary<string, string> ToolEnvironment = new(
        StringComparer.Ordinal
    );

    private static void ApplyToolEnvironment(
        System.Diagnostics.ProcessStartInfo info,
        Dictionary<string, string>? env
    )
    {
        foreach (var pair in ToolEnvironment)
            info.Environment[pair.Key] = pair.Value;
        if (env is not null)
            foreach (var pair in env)
                info.Environment[pair.Key] = pair.Value;
    }

    /// <summary>
    /// Selects the Xcode for an Apple SDK build before any compilation starts. Precedence:
    /// --xcode, DOTNATIVE_XCODE, the project's DotNativeXcode, then auto-detection.
    /// Strict mode: release publishing, --strict-xcode, DOTNATIVE_STRICT_XCODE or DotNativeStrictXcode.
    /// </summary>
    private static async Task<AppleToolchain?> PrepareAppleToolchain(
        string platform,
        string targetFramework,
        string dotnet,
        string project,
        string? xcodeOption,
        bool strictOption,
        bool release
    )
    {
        if (platform is not ("ios" or "macos") || !OperatingSystem.IsMacOS())
            return null;
        var probe = SystemProbe.Shared;
        using var evaluation = JsonDocument.Parse(
            await Capture(
                dotnet,
                ["msbuild", project, "-nologo", "-getProperty:DotNativeXcode,DotNativeStrictXcode"]
            )
        );
        var properties = evaluation.RootElement.GetProperty("Properties");
        var projectXcode = properties.GetProperty("DotNativeXcode").GetString();
        var projectStrict = properties.GetProperty("DotNativeStrictXcode").GetString();

        XcodeInstall? chosen = null;
        string? chosenSource = null;
        if (xcodeOption is not null)
            (chosen, chosenSource) = (
                AppleToolchains.ReadXcodeOrThrow(probe, xcodeOption, "--xcode"),
                "--xcode"
            );
        else if (probe.Environment("DOTNATIVE_XCODE") is { } fromEnvironment)
            (chosen, chosenSource) = (
                AppleToolchains.ReadXcodeOrThrow(probe, fromEnvironment, "DOTNATIVE_XCODE"),
                "DOTNATIVE_XCODE"
            );
        else if (!string.IsNullOrWhiteSpace(projectXcode))
            (chosen, chosenSource) = (
                AppleToolchains.ReadXcodeOrThrow(
                    probe,
                    Path.Combine(Path.GetDirectoryName(project)!, projectXcode.Trim()),
                    "DotNativeXcode"
                ),
                "DotNativeXcode"
            );

        string? strictSource =
            release ? "release publishing"
            : strictOption ? "--strict-xcode"
            : IsTrue(probe.Environment("DOTNATIVE_STRICT_XCODE")) ? "DOTNATIVE_STRICT_XCODE"
            : IsTrue(projectStrict) ? "DotNativeStrictXcode"
            : null;
        var options = new XcodeOptions(
            chosen,
            chosenSource,
            strictSource is not null,
            strictSource,
            string.Equals(
                probe.Environment("ValidateXcodeVersion"),
                "false",
                StringComparison.OrdinalIgnoreCase
            )
        );
        var toolchain = AppleToolchains.Resolve(probe, dotnet, targetFramework, options);
        foreach (var pair in toolchain.Environment)
            ToolEnvironment[pair.Key] = pair.Value;
        Console.WriteLine($"Apple toolchain: {toolchain.Summary}");
        if (toolchain.Warning is { } warning)
            WriteWarning(warning);
        return toolchain;
    }

    private static bool IsTrue(string? value) =>
        value is not null
        && (value.Equals("true", StringComparison.OrdinalIgnoreCase) || value == "1");

    private static void WriteWarning(string message)
    {
        var color =
            !Console.IsErrorRedirected && Environment.GetEnvironmentVariable("NO_COLOR") is null;
        Console.Error.WriteLine(
            color ? $"\u001b[33mwarning:\u001b[0m {message}" : $"warning: {message}"
        );
    }
}
