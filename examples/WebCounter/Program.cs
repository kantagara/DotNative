using System;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using DotNative;
using DotNative.FilePicker;
using DotNative.Web;
using Microsoft.Extensions.DependencyInjection;

[assembly: SupportedOSPlatform("browser")]

var services = new ServiceCollection().AddFilePicker().BuildServiceProvider();
BrowserHost.Start(new Demo(services.GetRequiredService<IFilePicker>()));

sealed class Demo(IFilePicker picker) : Component
{
    private readonly Counter.App counter = new();
    private readonly State<string> status = new("Files stay on this device.");
    private readonly State<bool> busy = new(false);

    public override Element Build() =>
        new VStack(
            counter,
            new VStack(
                new Button("Choose file", () => _ = PickAsync())
                    .Enabled(!busy.Value)
                    .Padding(12)
                    .CornerRadius(8)
                    .BackgroundColor(new Color(23, 33, 55))
                    .ForegroundColor(Color.White),
                new Button("Choose files", () => _ = PickAsync(true))
                    .Enabled(!busy.Value)
                    .Padding(12)
                    .CornerRadius(8)
                    .BackgroundColor(new Color(23, 33, 55))
                    .ForegroundColor(Color.White),
                new Text(status.Value).FontSize(15)
            )
                .Spacing(12)
                .Padding(24)
        );

    private async Task PickAsync(bool many = false)
    {
        if (busy.Value)
            return;
        busy.Value = true;
        try
        {
            if (many)
            {
                var files = await picker.PickManyAsync();
                try
                {
                    var bytes = new byte[65536];
                    long length = 0;
                    foreach (var item in files)
                    {
                        await using var input = await item.OpenReadAsync();
                        int read;
                        while ((read = await input.ReadAsync(bytes.AsMemory())) != 0)
                            length += read;
                    }
                    status.Value =
                        files.Count == 0
                            ? "Selection cancelled"
                            : $"{files.Count} files · {length} bytes";
                }
                finally
                {
                    foreach (var item in files)
                        await item.DisposeAsync();
                }
                return;
            }
            await using var file = await picker.PickAsync();
            if (file is null)
            {
                status.Value = "Selection cancelled";
                return;
            }
            status.Value = $"Reading {file.Name}…";
            await using var stream = await file.OpenReadAsync();
            var buffer = new byte[65536];
            long total = 0;
            uint checksum = 2166136261;
            int count;
            while ((count = await stream.ReadAsync(buffer.AsMemory())) != 0)
            {
                total += count;
                for (int i = 0; i < count; i++)
                    checksum = unchecked((checksum ^ buffer[i]) * 16777619);
            }
            status.Value = $"{file.Name} · {total} bytes · FNV-1a {checksum:x8}";
        }
        catch (Exception error)
        {
            status.Value = $"Cannot read file: {error.Message}";
        }
        finally
        {
            busy.Value = false;
        }
    }
}
