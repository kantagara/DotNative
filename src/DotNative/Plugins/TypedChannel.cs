using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace DotNative.Plugins;

/// <summary>
/// The runtime under generated typed clients: contract handshake, async and sync calls and
/// streams over a <see cref="PlatformChannels"/> session. Only throws
/// <see cref="NativeChannelException"/>, <see cref="OperationCanceledException"/> and
/// <see cref="ObjectDisposedException"/> for native failures.
/// </summary>
public sealed class TypedChannel
{
    private static readonly ConditionalWeakTable<
        IPlatformChannels,
        ConcurrentDictionary<(string Name, uint Version, string Hash), TypedChannel>
    > Cache = new();
    private static readonly IReadOnlyDictionary<string, object?> NoArguments = new Dictionary<
        string,
        object?
    >(0);

    private readonly PlatformChannels _channels;
    private readonly object _gate = new();
    private volatile bool _verified;
    private volatile NativeContractMismatchException? _mismatch;
    private TaskCompletionSource<bool>? _handshake;

    private TypedChannel(PlatformChannels channels, NativeContract contract) =>
        (_channels, Contract) = (channels, contract);

    public NativeContract Contract { get; }

    /// <summary>Returns the one instance for a session and contract.</summary>
    public static TypedChannel Get(IPlatformChannels channels, NativeContract contract)
    {
        ArgumentNullException.ThrowIfNull(channels);
        ArgumentNullException.ThrowIfNull(contract);
        if (channels is not PlatformChannels owner)
            throw new NotSupportedException(
                "Typed channels require the DotNative PlatformChannels implementation."
            );
        return Cache
            .GetOrCreateValue(channels)
            .GetOrAdd(
                (contract.Name, contract.Version, contract.Hash),
                static (_, state) => new TypedChannel(state.owner, state.contract),
                (owner, contract)
            );
    }

    /// <summary>
    /// Completes the contract handshake (once per session) without calling a method, so a caller
    /// that must keep two requests ordered knows that its next <see cref="InvokeAsync"/> hands
    /// the request to the dispatcher synchronously. Throws what the first call would throw
    /// (<see cref="NativeContractMismatchException"/>, handshake timeout, transport failure).
    /// </summary>
    public async Task VerifyAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await EnsureHandshakeAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (Convert(error) is { } mapped)
        {
            throw mapped;
        }
    }

    public async Task<object?> InvokeAsync(
        string method,
        IReadOnlyDictionary<string, object?>? arguments,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentException.ThrowIfNullOrEmpty(method);
        try
        {
            await EnsureHandshakeAsync(cancellationToken).ConfigureAwait(false);
            return await _channels
                .Get(Contract.Id)
                .InvokeAsync(method, arguments ?? NoArguments, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception error) when (Convert(error) is { } mapped)
        {
            throw mapped;
        }
    }

    public object? Invoke(string method, IReadOnlyDictionary<string, object?>? arguments)
    {
        ArgumentException.ThrowIfNullOrEmpty(method);
        try
        {
            EnsureHandshakeSync();
            return _channels.InvokeSync(Contract.Id, method, arguments ?? NoArguments);
        }
        catch (Exception error) when (Convert(error) is { } mapped)
        {
            throw mapped;
        }
    }

    public async IAsyncEnumerable<object?> StreamAsync(
        string method,
        IReadOnlyDictionary<string, object?>? arguments,
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        ArgumentException.ThrowIfNullOrEmpty(method);
        try
        {
            await EnsureHandshakeAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (Convert(error) is { } mapped)
        {
            throw mapped;
        }
        var events = new EventChannel(_channels, Contract.Name + "#" + method, Contract.Version);
        var enumerator = events
            .ReadAllAsync(arguments ?? NoArguments, cancellationToken)
            .GetAsyncEnumerator(cancellationToken);
        try
        {
            while (true)
            {
                object? value;
                try
                {
                    if (!await enumerator.MoveNextAsync().ConfigureAwait(false))
                        yield break;
                    value = enumerator.Current;
                }
                catch (Exception error) when (Convert(error) is { } mapped)
                {
                    throw mapped;
                }
                yield return value;
            }
        }
        finally
        {
            await enumerator.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Maps a runtime failure to the typed error surface; null keeps the original.</summary>
    private static Exception? Convert(Exception error) =>
        error switch
        {
            NativeChannelException => null,
            PluginException plugin => NativeChannelException.From(plugin),
            InvalidDataException data => new NativeChannelException("invalid_data", data.Message),
            System.Text.DecoderFallbackException decoding => new NativeChannelException(
                "invalid_data",
                decoding.Message
            ),
            EndOfStreamException truncated => new NativeChannelException(
                "invalid_data",
                truncated.Message
            ),
            _ => null,
        };

    private Task EnsureHandshakeAsync(CancellationToken cancellationToken)
    {
        if (_verified)
            return Task.CompletedTask;
        if (_mismatch is { } mismatch)
            return Task.FromException(mismatch);
        TaskCompletionSource<bool> shared;
        bool leader = false;
        lock (_gate)
        {
            if (_verified)
                return Task.CompletedTask;
            if (_mismatch is { } cached)
                return Task.FromException(cached);
            if (_handshake is null)
            {
                _handshake = new(TaskCreationOptions.RunContinuationsAsynchronously);
                leader = true;
            }
            shared = _handshake;
        }
        if (leader)
            _ = RunHandshakeAsync(shared);
        return shared.Task.WaitAsync(cancellationToken);
    }

    private async Task RunHandshakeAsync(TaskCompletionSource<bool> shared)
    {
        try
        {
            // The shared handshake is not tied to the first caller's token.
            using var timeout = new CancellationTokenSource();
            if (_channels.SyncTimeout != Timeout.InfiniteTimeSpan)
                timeout.CancelAfter(_channels.SyncTimeout);
            object? reply = null;
            bool legacy = false;
            try
            {
                reply = await _channels
                    .Get(Contract.MetaId)
                    .InvokeAsync("describe", NoArguments, timeout.Token)
                    .ConfigureAwait(false);
            }
            catch (PluginException error) when (IsLegacy(error))
            {
                legacy = true;
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                throw new NativeChannelException(
                    "sync_timeout",
                    $"{Contract.Name}: the contract handshake did not complete within {_channels.SyncTimeout.TotalSeconds:0.###} s."
                );
            }
            Complete(shared, legacy ? null : Verify(reply));
        }
        catch (Exception error)
        {
            lock (_gate)
                _handshake = null; // Transport and disposal failures are not cached.
            shared.TrySetException(error);
        }
    }

    private void EnsureHandshakeSync()
    {
        if (_verified)
            return;
        if (_mismatch is { } mismatch)
            throw mismatch;
        object? reply;
        try
        {
            reply = _channels.InvokeSync(Contract.MetaId, "describe", NoArguments);
        }
        catch (PluginException error) when (IsLegacy(error))
        {
            _verified = true;
            return;
        }
        var failure = Verify(reply);
        if (failure is not null)
        {
            _mismatch = failure;
            throw failure;
        }
        _verified = true;
    }

    private void Complete(
        TaskCompletionSource<bool> shared,
        NativeContractMismatchException? failure
    )
    {
        if (failure is not null)
        {
            _mismatch = failure;
            shared.TrySetException(failure);
        }
        else
        {
            _verified = true;
            shared.TrySetResult(true);
        }
    }

    private static bool IsLegacy(PluginException error) =>
        error.Code is "missing_plugin" or "not_implemented";

    private NativeContractMismatchException? Verify(object? reply)
    {
        if (
            reply is not IReadOnlyDictionary<string, object?> fields
            || fields.GetValueOrDefault("hash") is not string hash
            || fields.GetValueOrDefault("version") is not long version
            || version < 0
            || version > uint.MaxValue
        )
            throw new NativeChannelException(
                "invalid_data",
                $"{Contract.Name}: the native contract description is malformed."
            );
        return version == Contract.Version && hash == Contract.Hash
            ? null
            : new NativeContractMismatchException(
                Contract.Name,
                Contract.Version,
                Contract.Hash,
                (uint)version,
                hash
            );
    }
}
