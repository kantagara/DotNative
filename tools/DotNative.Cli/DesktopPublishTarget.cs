using System.Runtime.InteropServices;

/// <summary>Validated options of <c>publish mac|windows|linux</c> and the desktop <c>run --bindings</c> build.</summary>
internal sealed record DesktopPublishRequest(
    string Platform,
    string? Project = null,
    string? Architecture = null,
    string? Runtime = null,
    string? Renderer = null,
    string? Output = null,
    string? Dotnet = null,
    bool Archive = true,
    bool Bundle = false,
    string? Icon = null,
    bool Package = false
);

/// <summary>Names of one desktop target. Pure, so tests cover every combination.</summary>
internal sealed record DesktopPublishTarget(
    string Platform,
    string Architecture,
    string RuntimeIdentifier,
    string RustTarget,
    string TargetFramework,
    string CoreLibrary,
    string ExecutableSuffix
)
{
    internal static DesktopPublishTarget Resolve(string platform, string architecture)
    {
        var cpu = architecture switch
        {
            "x64" => "x86_64",
            "arm64" => "aarch64",
            _ => throw new ArgumentException(
                $"Unsupported architecture '{architecture}'. Use x64 or arm64."
            ),
        };
        return platform switch
        {
            "windows" => new(
                platform,
                architecture,
                "win-" + architecture,
                cpu + "-pc-windows-msvc",
                // Managed plugins may use Windows Runtime projections, as in the preview host.
                "net10.0-windows10.0.19041.0",
                "core.dll",
                ".exe"
            ),
            "linux" => new(
                platform,
                architecture,
                "linux-" + architecture,
                cpu + "-unknown-linux-gnu",
                "net10.0",
                "libcore.so",
                ""
            ),
            _ => throw new ArgumentException($"Unsupported desktop platform: {platform}"),
        };
    }

    internal static string HostArchitecture() =>
        RuntimeInformation.ProcessArchitecture switch
        {
            System.Runtime.InteropServices.Architecture.Arm64 => "arm64",
            System.Runtime.InteropServices.Architecture.X64 => "x64",
            var other => throw new NotSupportedException(
                $"Desktop publishing needs an x64 or ARM64 host (found {other})."
            ),
        };

    /// <summary>Debug symbols and build by-products that do not belong in the shipped folder.</summary>
    internal static bool IsSymbolFile(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".pdb" or ".dbg" or ".dwp" or ".dsym";

    /// <summary>
    /// Link inputs the WinUI bridge publish leaves beside its DLL; the application
    /// only loads the DLL, its activation manifest, resources and the runtime.
    /// </summary>
    internal static bool IsBuildByproduct(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".lib" or ".exp" or ".a" or ".rlib" or ".d";
}
