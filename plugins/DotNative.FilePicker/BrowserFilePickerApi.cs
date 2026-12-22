using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;

namespace DotNative.FilePicker;

[SupportedOSPlatform("browser")]
internal sealed partial class BrowserFilePickerApi : IFilePickerApi
{
    private const string Module = "dotnative.file-picker";

    public async Task<FilePickerSelection?> PickAsync(long operation)
    {
        var handle = await Pick(
            operation.ToString(System.Globalization.CultureInfo.InvariantCulture)
        );
        if (handle == 0)
            return null;
        try
        {
            return new(handle, Name(handle), checked((long)Length(handle)));
        }
        catch
        {
            Release(handle);
            throw;
        }
    }

    public async Task<FilePickerSelection[]> PickManyAsync(long operation)
    {
        var ids = await PickMany(
            operation.ToString(System.Globalization.CultureInfo.InvariantCulture)
        );
        var handles = ids.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(id => int.Parse(id, System.Globalization.CultureInfo.InvariantCulture))
            .ToArray();
        try
        {
            return handles
                .Select(h => new FilePickerSelection(h, Name(h), checked((long)Length(h))))
                .ToArray();
        }
        catch
        {
            foreach (var h in handles)
                Release(h);
            throw;
        }
    }

    [JSImport("pickMany", Module)]
    private static partial Task<string> PickMany(string operation);

    public Task CancelPickAsync(long operation)
    {
        Cancel(operation.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return Task.CompletedTask;
    }

    public Task<long> OpenReadAsync(long handle) =>
        Task.FromResult((long)Open(checked((int)handle)));

    public async Task<byte[]> ReadAsync(long handle, int count)
    {
        using var chunk = await Read(checked((int)handle), count);
        return Bytes(chunk);
    }

    public Task CloseStreamAsync(long handle)
    {
        Close(checked((int)handle));
        return Task.CompletedTask;
    }

    public Task ReleaseFileAsync(long handle)
    {
        Release(checked((int)handle));
        return Task.CompletedTask;
    }

    [JSImport("pick", Module)]
    private static partial Task<int> Pick(string operation);

    [JSImport("cancel", Module)]
    private static partial void Cancel(string operation);

    [JSImport("name", Module)]
    private static partial string Name(int handle);

    [JSImport("length", Module)]
    private static partial double Length(int handle);

    [JSImport("open", Module)]
    private static partial int Open(int handle);

    [JSImport("read", Module)]
    private static partial Task<JSObject> Read(int handle, int count);

    [JSImport("bytes", Module)]
    private static partial byte[] Bytes(JSObject chunk);

    [JSImport("close", Module)]
    private static partial void Close(int handle);

    [JSImport("release", Module)]
    private static partial void Release(int handle);
}
