using DotNative;
using DotNative.Plugins;

internal static class DesktopContextMenuTests
{
    private sealed class Transport : IPluginTransport
    {
        internal PlatformChannels Channels = null!;
        internal long Selection;

        public void SendPlugin(ReadOnlySpan<byte> packet)
        {
            var call = (Dictionary<string, object?>)PluginCodec.Decode(packet[16..])!;
            var rows = (System.Collections.IList)call["arguments"]!;
            if (
                call["method"] is not "popup"
                || rows.Count != 2
                || ((Dictionary<string, object?>)rows[0]!)["enabled"] is not false
                || ((Dictionary<string, object?>)rows[1]!)["checked"] is not true
            )
                throw new Exception("Unexpected context menu request");
            byte[] payload = PluginCodec.Encode(Selection);
            byte[] reply = new byte[12 + payload.Length];
            packet[..8].CopyTo(reply);
            payload.CopyTo(reply, 12);
            Channels.AcceptReply(reply);
        }
    }

    internal static void Run()
    {
        try
        {
            DesktopContextMenu.ShowAsync(new MenuItem("Pin", () => { })).GetAwaiter().GetResult();
            throw new Exception("Popup accepted without an application session");
        }
        catch (InvalidOperationException error)
            when (error.Message.Contains("No DotNative application context")) { }
        var ui = new Dispatcher();
        var transport = new Transport();
        using var channels = new PlatformChannels(ui, transport);
        transport.Channels = channels;
        var runtime = new PluginRuntimeContext(channels, new(NativePlatform.Windows));
        var calls = 0;
        foreach (var id in new[] { 0, 1, 3, 2 })
        {
            transport.Selection = id;
            MenuItem[] items =
            [
                new MenuItem("Disabled", () => calls += 10).Enabled(false),
                new MenuItem("Pin", () => calls++).Checked(true),
            ];
            var task = DesktopContextMenu.ShowAsync(runtime, items, default);
            items[1] = new MenuItem("Changed", () => calls += 100);
            if (
                !SpinWait.SpinUntil(
                    () =>
                    {
                        ui.Drain();
                        return task.IsCompleted;
                    },
                    5000
                )
            )
                throw new Exception("Popup timeout");
            if (task.GetAwaiter().GetResult() != (id == 2) || calls != (id == 2 ? 1 : 0))
                throw new Exception("Unexpected context command");
        }
        try
        {
            DesktopContextMenu.ShowAsync(runtime, [], default).GetAwaiter().GetResult();
            throw new Exception("Empty popup accepted");
        }
        catch (ArgumentOutOfRangeException) { }
    }
}
