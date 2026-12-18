using System.Globalization;

namespace DotNative.Plugins;

/// <summary>
/// An error reported by the native side of a typed channel, or by the typed runtime
/// itself (<c>invalid_data</c>, <c>sync_timeout</c>, <c>sync_not_completed</c>, ...).
/// Typed errors declared with a generated <c>[NativeError]</c> class derive from it.
/// </summary>
public class NativeChannelException(string code, string message, object? details = null)
    : PluginException(code, message, details)
{
    internal static NativeChannelException From(PluginException error) =>
        error as NativeChannelException ?? new(error.Code, error.Message, error.Details);
}

/// <summary>The C# contract and the native implementation were generated from different contracts.</summary>
public sealed class NativeContractMismatchException : NativeChannelException
{
    public NativeContractMismatchException(
        string channel,
        uint expectedVersion,
        string expectedHash,
        uint? actualVersion,
        string? actualHash
    )
        : base(
            "contract_mismatch",
            $"{channel}: C# contract is v{expectedVersion} (hash {expectedHash}), native implementation is v{actualVersion?.ToString(CultureInfo.InvariantCulture) ?? "?"} (hash {actualHash ?? "?"}). Run 'dotnative plugin generate' and rebuild the native plugin."
        )
    {
        Channel = channel;
        ExpectedVersion = expectedVersion;
        ExpectedHash = expectedHash;
        ActualVersion = actualVersion;
        ActualHash = actualHash;
    }

    public string Channel { get; }
    public uint ExpectedVersion { get; }
    public string ExpectedHash { get; }
    public uint? ActualVersion { get; }
    public string? ActualHash { get; }
}
