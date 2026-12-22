using DotNative.Hosting;
using DotNative.Plugins;

namespace DotNative;

/// <summary>Shows a one-shot native menu at the desktop pointer from a UI callback.</summary>
public static class DesktopContextMenu
{
    /// <summary>Attach a desktop popup to this control. Rebuild to update its items.</summary>
    public static T ContextMenu<T>(this T node, params MenuItem[] items)
        where T : Node
    {
        ArgumentNullException.ThrowIfNull(items);
        var snapshot = items.ToArray();
        Validate(snapshot);
        return node.OnContextRequested(() => _ = OpenAsync(snapshot));
    }

    private static async Task OpenAsync(MenuItem[] items)
    {
        try
        {
            await ShowAsync(items);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Context menu failed: {error}");
        }
    }

    /// <summary>Returns true after a selected command completes, or false on dismissal.</summary>
    public static Task<bool> ShowAsync(params MenuItem[] items) =>
        ShowAsync(PluginRuntime.Current, items, ApplicationSession.Ambient!.Stopping);

    internal static async Task<bool> ShowAsync(
        PluginRuntimeContext runtime,
        MenuItem[] items,
        CancellationToken stopping
    )
    {
        if (
            runtime.Target.Platform
            is not (NativePlatform.MacOS or NativePlatform.Windows or NativePlatform.Linux)
        )
            throw new PlatformNotSupportedException("Context menus require a desktop host.");
        ArgumentNullException.ThrowIfNull(items);
        var snapshot = items.ToArray();
        Validate(snapshot);
        var rows = new object[snapshot.Length];
        for (int i = 0; i < snapshot.Length; i++)
            rows[i] = new MenuEntry("", snapshot[i], null).Encode(i + 1);
        var channel = runtime.Channels.Get("dotnative.desktop-menu");
        var result = await channel.InvokeAsync("popup", rows, stopping);
        stopping.ThrowIfCancellationRequested();
        if (result is not long id || id < 1 || id > snapshot.Length || !snapshot[id - 1].IsEnabled)
            return false;
        await snapshot[id - 1].InvokeAsync();
        return true;
    }

    private static void Validate(MenuItem[] items)
    {
        if (items.Length is < 1 or > 256)
            throw new ArgumentOutOfRangeException(nameof(items));
        for (int i = 0; i < items.Length; i++)
        {
            var item = items[i];
            ArgumentNullException.ThrowIfNull(item);
            if (
                item.Gesture != null
                || item.CommandRole != MenuRole.Normal
                || item.Title.Contains('\0')
                || item.Title.Contains('\t')
            )
                throw new ArgumentException(
                    "Context items require plain titles without tabs, shortcuts or menu roles.",
                    nameof(items)
                );
        }
    }
}
