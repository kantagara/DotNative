using DotNative.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace DotNative.FilePicker;

public interface IFilePicker
{
    Task<PickedFile?> PickAsync(CancellationToken cancellationToken = default);
}

public static class FilePickerServices
{
    public static IServiceCollection AddFilePicker(this IServiceCollection services)
    {
        services.AddFilePickerApi();
        services.TryAddSingleton<IFilePicker, ChannelFilePicker>();
        return services;
    }
}

internal sealed class ChannelFilePicker(IFilePickerApi api, IPlatformChannels channels)
    : IFilePicker
{
    private static long _operation;

    public async Task<PickedFile?> PickAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var operation = Interlocked.Increment(ref _operation);
        // Complete the contract handshake first. Once it has run, PickAsync below hands the
        // request to the dispatcher synchronously, so a cancelPick sent from the token
        // registration is always ordered after the pick it refers to (the dispatcher is FIFO).
        // Without this the first pick and its cancelPick would both wait on the handshake and
        // could be sent in either order, leaving the dialog open after a cancelled pick.
        await TypedChannel
            .Get(channels, FilePickerApiRegistration.Contract)
            .VerifyAsync(cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        // The token is deliberately not part of the contract method: keep receiving the
        // original result after cancellation. A selected file can race the cancel message
        // and its handle still needs releasing.
        var pending = api.PickAsync(operation);
        using var registration = cancellationToken.Register(() => _ = CancelPick(operation));
        var selection = await pending.ConfigureAwait(false);
        if (selection is null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
        var file = new PickedFile(api, selection.Handle, selection.Name, selection.Length);
        if (cancellationToken.IsCancellationRequested)
        {
            await file.DisposeAsync();
            cancellationToken.ThrowIfCancellationRequested();
        }
        return file;
    }

    private async Task CancelPick(long operation)
    {
        try
        {
            await api.CancelPickAsync(operation).ConfigureAwait(false);
        }
        catch (Exception)
        { /* Original request owns transport/session failure reporting. */
        }
    }
}

public sealed class PickedFile : IAsyncDisposable
{
    private readonly IFilePickerApi api;
    private readonly long handle;

    internal PickedFile(IFilePickerApi api, long handle, string name, long? length) =>
        (this.api, this.handle, Name, Length) = (api, handle, name, length);

    private int _disposed;
    public string Name { get; }
    public long? Length { get; }

    public async Task<Stream> OpenReadAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        // Once a resource-creating request is sent, receive its handle before
        // observing cancellation so a late native success cannot leak a stream.
        // The token is therefore not part of the contract method.
        cancellationToken.ThrowIfCancellationRequested();
        var stream = await api.OpenReadAsync(handle).ConfigureAwait(false);
        var reader = new PluginReadStream(api, stream);
        if (cancellationToken.IsCancellationRequested)
        {
            await reader.DisposeAsync();
            cancellationToken.ThrowIfCancellationRequested();
        }
        return reader;
    }

    /// <summary>Releases a native resource; session teardown owns whatever is left.</summary>
    internal static async Task Release(Func<Task> call)
    {
        try
        {
            await call().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        { /* Session reset owns remaining native resources. */
        }
        catch (PluginException error) when (error.Code == "disconnected") { }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            await Release(() => api.ReleaseFileAsync(handle)).ConfigureAwait(false);
    }
}

internal sealed class PluginReadStream(IFilePickerApi api, long handle) : Stream
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _disposed;
    public override bool CanRead => !_disposed;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException("Use ReadAsync for native plugin streams.");

    public override Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    ) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (buffer.Length == 0)
                return 0;
            // Do not cancel an in-flight read: discarding returned bytes would
            // advance the native stream and silently corrupt the next read.
            var count = Math.Min(buffer.Length, 65536);
            var bytes = await api.ReadAsync(handle, count).ConfigureAwait(false);
            if (bytes.Length > count)
                throw new InvalidDataException("Invalid file read result.");
            bytes.CopyTo(buffer);
            return bytes.Length;
        }
        finally
        {
            _gate.Release();
        }
    }

    public override async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_disposed)
            {
                _disposed = true;
                await PickedFile.Release(() => api.CloseStreamAsync(handle)).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
        GC.SuppressFinalize(this);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
            throw new NotSupportedException("Use await using for plugin streams.");
        base.Dispose(disposing);
    }

    public override void Flush() => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException();
}
