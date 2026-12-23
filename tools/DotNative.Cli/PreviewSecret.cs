using System.Diagnostics;
using System.Security.Cryptography;

/// <summary>
/// Per-launch secret shared by the managed preview host and the native
/// renderer (see native/core/src/dev_host.rs). Passed only through child
/// process environments — never on a command line, in MSBuild properties or in
/// console output.
/// </summary>
internal static class PreviewSecret
{
    public const string TokenVariable = "DOTNATIVE_PREVIEW_TOKEN";
    public const string PortVariable = "DOTNATIVE_PREVIEW_PORT";
    public const string PortFileVariable = "DOTNATIVE_PREVIEW_PORT_FILE";

    /// <summary>256 bits from the OS CSPRNG, hex encoded.</summary>
    public static string NewToken() => RandomNumberGenerator.GetHexString(64, lowercase: true);

    /// <summary>The secret from this process's environment, or a new one.</summary>
    public static string SuppliedOrNew() =>
        Environment.GetEnvironmentVariable(TokenVariable) is { Length: > 0 } supplied
            ? supplied
            : NewToken();

    /// <summary>Reads the ephemeral port the host published after binding.</summary>
    public static async Task<int> ReadPort(
        string file,
        Process host,
        CancellationToken cancellation
    )
    {
        while (true)
        {
            if (
                File.Exists(file)
                && int.TryParse(
                    (await File.ReadAllTextAsync(file, cancellation)).Trim(),
                    out var port
                )
                && port is > 0 and <= ushort.MaxValue
            )
                return port;
            if (host.HasExited)
                throw new InvalidOperationException(
                    "Preview host exited before publishing its port."
                );
            await Task.Delay(50, cancellation);
        }
    }
}
