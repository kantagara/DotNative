namespace DotNative.Plugins;

public enum NativeCallbackKind
{
    Unknown,
    Sync,
    SyncBackground,
    Async,
    AsyncBackground,
}

/// <summary>Dispatches native-to-C# calls of one contract. Generated code derives from it.</summary>
public abstract class NativeCallbackHandler
{
    public abstract NativeContract Contract { get; }

    /// <summary>How <paramref name="method"/> must be invoked; Unknown when it does not exist.</summary>
    public abstract NativeCallbackKind Describe(string method);

    public virtual object? Invoke(string method, IReadOnlyDictionary<string, object?> arguments) =>
        throw new NativeChannelException(
            "not_implemented",
            $"Callback method '{method}' is not implemented synchronously."
        );

    public virtual ValueTask<object?> InvokeAsync(
        string method,
        IReadOnlyDictionary<string, object?> arguments,
        CancellationToken cancellationToken
    ) =>
        throw new NativeChannelException(
            "not_implemented",
            $"Callback method '{method}' is not implemented asynchronously."
        );
}

public static class NativeCallbacks
{
    /// <summary>One handler per contract and session; disposing unregisters.</summary>
    /// <exception cref="InvalidOperationException">A handler is already registered for the contract.</exception>
    public static IDisposable Register(IPlatformChannels channels, NativeCallbackHandler handler)
    {
        ArgumentNullException.ThrowIfNull(channels);
        ArgumentNullException.ThrowIfNull(handler);
        return channels is PlatformChannels owner
            ? owner.RegisterHost(handler)
            : throw new NotSupportedException(
                "Native callbacks require the DotNative PlatformChannels implementation."
            );
    }
}
