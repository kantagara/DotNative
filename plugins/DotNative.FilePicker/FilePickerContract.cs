using System;
using System.Threading.Tasks;
using DotNative.Plugins;

namespace DotNative.FilePicker;

/// <summary>
/// The wire contract of <c>dotnative.file-picker</c>. Method names and argument and result shapes
/// are the original untyped protocol, byte for byte, so natives and managed code of different
/// releases stay compatible. Native sources are generated from this file:
/// <c>dotnet run --project tools/DotNative.Cli -- plugin generate --project plugins/DotNative.FilePicker</c>.
/// <para>
/// Every method is asynchronous on purpose. A synchronous <c>read</c> would block the UI thread
/// on file I/O, and <c>pick</c> only completes when the user dismisses the system picker.
/// </para>
/// <para>
/// There is no <c>CancellationToken</c> on any method, again on purpose. Cancelling a request
/// would stop the managed side from receiving its reply, but a file can be selected while the
/// cancellation is in flight and its handle must still reach managed code to be released, and
/// reads must never be abandoned in flight (their bytes would be dropped and the native stream
/// advanced). The caller's token is turned into the operation-scoped <see cref="CancelPickAsync"/>.
/// </para>
/// </summary>
[NativeChannel("dotnative.file-picker", Version = 1)]
internal interface IFilePickerApi
{
    /// <summary>Shows the picker for <paramref name="operation"/>. Null when the user dismissed it or it was cancelled.</summary>
    Task<FilePickerSelection?> PickAsync(long operation);

    Task<FilePickerSelection[]> PickManyAsync(long operation);

    /// <summary>Dismisses the picker of <paramref name="operation"/> (completing its pick with null); a no-op for any other operation.</summary>
    Task CancelPickAsync(long operation);

    /// <summary>Opens a read-only stream on a picked file and returns the stream handle.</summary>
    Task<long> OpenReadAsync(long handle);

    /// <summary>Reads up to <paramref name="count"/> (1 to 65536) bytes; an empty array is the end of the stream.</summary>
    Task<byte[]> ReadAsync(long handle, int count);

    Task CloseStreamAsync(long handle);

    Task ReleaseFileAsync(long handle);
}

/// <summary>A picked file: <c>{handle, name, length}</c> on the wire; <c>length</c> is null when unknown.</summary>
internal sealed record FilePickerSelection(long Handle, string Name, long? Length);
