using System.Reflection;

/// <summary>Validated options for a platform SDK (bindings) build, from run/publish/bindings-demo.</summary>
internal sealed record BindingsRequest(
    string Platform,
    string? Project = null,
    string? Device = null,
    string? Team = null,
    string? Runtime = null,
    string? Renderer = null,
    string? Dotnet = null,
    bool BuildOnly = false,
    string? PublishProfile = null,
    string? ApplicationId = null,
    string? Xcode = null,
    bool StrictXcode = false,
    bool Release = false,
    bool CompressApk = false
)
{
    internal static BindingsRequest From(CliArguments arguments) =>
        new(
            arguments.Positional(0)
                ?? throw new CliUsageException("Missing platform.", arguments.Command.Name),
            arguments.Value("--project"),
            arguments.Value("--device"),
            arguments.Value("--team"),
            arguments.Value("--runtime"),
            arguments.Value("--renderer"),
            arguments.Value("--dotnet"),
            arguments.Has("--build-only"),
            arguments.Value("--publish-profile"),
            arguments.Value("--application-id"),
            arguments.Value("--xcode"),
            arguments.Has("--strict-xcode"),
            arguments.Has("--release"),
            arguments.Has("--compress-apk")
        );
}

internal static partial class Preview
{
    private static string CliVersion =>
        typeof(Preview)
            .Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion.Split('+')[0]
        ?? "unknown";
}
