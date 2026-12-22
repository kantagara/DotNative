using System.Buffers.Binary;
using DotNative;
using DotNative.Plugins;

internal static class DesktopMenuTests
{
    private sealed class Editor : Component
    {
        internal readonly State<bool> Dirty = new(false);
        internal readonly State<int> Version = new(1);
        internal readonly State<bool> ShowStatus = new(true);
        internal int Saved;
        internal readonly State<string> Caption = new("Start");

        internal Func<CancellationToken, Task<bool>>? Guard;

        public override DesktopWindowOptions BuildWindow() =>
            new(Caption.Value, 480, 320) { CanCloseAsync = Guard };

        public override Element Build() => new Text("Editor");

        public override MenuBar BuildMenu()
        {
            int version = Version.Value;
            return new MenuBar(
                new Menu(
                    "File",
                    new MenuItem("Save", () => Saved = version)
                        .Shortcut(Key.S, Modifier.Primary)
                        .Enabled(Dirty.Value),
                    new MenuItem("Save As", () => Task.CompletedTask).Shortcut(
                        Key.S,
                        Modifier.Primary,
                        Modifier.Shift
                    ),
                    new MenuItem("Show status", () => ShowStatus.Value = !ShowStatus.Value)
                        .Checked(ShowStatus.Value)
                        .Enabled(Dirty.Value)
                )
            );
        }
    }

    private sealed class Transport : IPluginTransport
    {
        internal PlatformChannels Channels = null!;
        internal List<string> Calls = [];
        internal byte[]? Pending;
        internal byte[]? Close;

        internal void RequestClose()
        {
            var request = Close ?? throw new Exception("Missing close listener");
            Close = null;
            Reply(request, null);
        }

        internal object? Installation;
        internal object? Changes;
        internal Dictionary<string, object?>? Window;

        public void SendPlugin(ReadOnlySpan<byte> packet)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(packet[12..]) != 1)
                return;
            var call = (Dictionary<string, object?>)PluginCodec.Decode(packet[16..])!;
            var method = (string)call["method"]!;
            Calls.Add(method);
            if (method == "nextClose")
                Close = packet.ToArray();
            else if (method == "next")
                Pending = packet.ToArray();
            else
            {
                if (method == "configure")
                    Window = (Dictionary<string, object?>)call["arguments"]!;
                if (method == "install")
                    Installation = call["arguments"];
                if (method == "update")
                    Changes = call["arguments"];
                Reply(packet, null);
            }
        }

        internal void Select(long id)
        {
            var pending = Pending ?? throw new Exception("Missing listener");
            Pending = null;
            Reply(pending, id);
        }

        private void Reply(ReadOnlySpan<byte> packet, object? result)
        {
            byte[] payload = PluginCodec.Encode(result);
            byte[] reply = new byte[12 + payload.Length];
            packet[..8].CopyTo(reply);
            payload.CopyTo(reply, 12);
            Channels.AcceptReply(reply);
        }
    }

    internal static void Run()
    {
        void Check(bool ok)
        {
            if (!ok)
                throw new Exception("Menu assertion failed");
        }
        foreach (
            var create in new Func<DesktopWindowOptions>[]
            {
                () => new("a\0b"),
                () => new(new string('a', 4097)),
                () => new("App", -1),
                () => new("App", 0, 32768),
            }
        )
        {
            try
            {
                create();
                throw new Exception("Invalid window settings accepted");
            }
            catch (ArgumentException) { }
        }
        var editor = new Editor();
        var menu = editor.BuildMenu();
        var mac = menu.Snapshot(NativePlatform.MacOS);
        var plain = mac[0].Item;
        var uncheckedItem = plain.Checked(false);
        Check(plain.IsChecked is null && uncheckedItem.IsChecked == false);
        Check(!mac[0].SameShape(mac[0] with { Item = uncheckedItem }));
        Check(mac[1].Gesture == new MenuShortcut(Key.S, Modifier.Primary | Modifier.Shift));
        foreach (var platform in new[] { NativePlatform.Linux, NativePlatform.Windows })
            Check(
                menu.Snapshot(platform)[1].Gesture
                    == new MenuShortcut(Key.S, Modifier.Ctrl | Modifier.Shift)
            );
        var cancel = plain.Shortcut(Key.Escape);
        var next = plain.Shortcut(Key.Tab, Modifier.Ctrl);
        var previous = plain.Shortcut(Key.Tab, Modifier.Ctrl, Modifier.Shift);
        var routing = new MenuBar(new Menu("View", cancel, next, previous));
        foreach (
            var target in new[]
            {
                NativePlatform.MacOS,
                NativePlatform.Windows,
                NativePlatform.Linux,
            }
        )
        {
            var keys = routing.Snapshot(target);
            Check(keys[0].Gesture == new MenuShortcut(Key.Escape, Modifier.None));
            Check(keys[1].Gesture == new MenuShortcut(Key.Tab, Modifier.Ctrl));
            Check(keys[2].Gesture == new MenuShortcut(Key.Tab, Modifier.Ctrl | Modifier.Shift));
        }
        foreach (
            var (key, modifiers) in new[]
            {
                (Key.Tab, Modifier.None),
                (Key.Tab, Modifier.Shift),
                (Key.Tab, Modifier.Alt),
                (Key.Tab, Modifier.Primary),
                (Key.Escape, Modifier.Ctrl),
            }
        )
        {
            try
            {
                plain.Shortcut(key, modifiers);
                throw new Exception("Reserved shortcut accepted");
            }
            catch (ArgumentException) { }
        }
        var shift = new MenuItem("Shift", () => { }).Shortcut(Key.S, Modifier.Shift);
        Check(shift.Gesture!.Value.Resolve(NativePlatform.Windows).Modifiers == Modifier.Shift);
        var control = new MenuItem("Control", () => { }).Shortcut(
            Key.S,
            Modifier.Ctrl | Modifier.Shift
        );
        var collision = new MenuBar(menu.Menus[0], new Menu("Other", control));
        Check(collision.Snapshot(NativePlatform.MacOS).Length == 4);
        try
        {
            collision.Snapshot(NativePlatform.Windows);
            throw new Exception("Duplicate shortcut accepted");
        }
        catch (ArgumentException) { }

        var ui = new Dispatcher();
        var transport = new Transport();
        using var channels = new PlatformChannels(ui, transport);
        transport.Channels = channels;
        using var lifetime = new CancellationTokenSource();
        using var host = new RenderHost(editor, ui, new NativeModel());
        host.AttachMenu(editor, channels, NativePlatform.Windows, lifetime.Token);
        void Until(Func<bool> condition)
        {
            if (
                !SpinWait.SpinUntil(
                    () =>
                    {
                        ui.Drain();
                        return condition();
                    },
                    5000
                )
            )
                throw new Exception("Menu timeout: " + string.Join(",", transport.Calls));
        }
        host.RenderNow();
        Until(() => transport.Pending != null);
        Until(() => transport.Window != null);
        Check(
            transport.Window!["title"] is "Start"
                && transport.Window["minimumWidth"] is 480L
                && transport.Window["minimumHeight"] is 320L
        );
        editor.Caption.Value = "First";
        editor.Caption.Value = "Édit ✔";
        Until(() => transport.Window!["title"] is "Édit ✔");
        var installation = (System.Collections.IList)transport.Installation!;
        Check(((Dictionary<string, object?>)installation[0]!)["checked"] is null);
        Check(((Dictionary<string, object?>)installation[2]!)["checked"] is true);
        transport.Select(3);
        Until(() => transport.Pending != null);
        Check(editor.ShowStatus.Value);
        transport.Select(1);
        Until(() => transport.Pending != null);
        Check(editor.Saved == 0);
        editor.Dirty.Value = true;
        Until(() => transport.Changes != null);
        var changes = (System.Collections.IList)transport.Changes!;
        Check(changes.Count == 2);
        Check(((Dictionary<string, object?>)changes[1]!)["checked"] is true);
        foreach (bool expected in new[] { false, true })
        {
            transport.Changes = null;
            Until(() => transport.Pending != null);
            transport.Select(3);
            Until(() => transport.Changes != null);
            Check(editor.ShowStatus.Value == expected);
            changes = (System.Collections.IList)transport.Changes!;
            Check(changes.Count == 1);
            var delta = (Dictionary<string, object?>)changes[0]!;
            Check(
                delta["id"] is 3L && delta["enabled"] is true && Equals(delta["checked"], expected)
            );
        }
        Until(() => transport.Pending != null);
        editor.Version.Value = 2;
        ui.Drain();
        transport.Select(1);
        Until(() => editor.Saved == 2);
        Check(transport.Calls.Count(x => x == "install") == 1);
        Check(transport.Calls.Count(x => x == "update") == 3);
        Check(transport.Calls.Count(x => x == "configure") == 2);
        var saving = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        int decisions = 0;
        editor.Guard = _ =>
            ++decisions switch
            {
                1 => saving.Task,
                2 => throw new IOException("Conflict"),
                _ => Task.FromResult(true),
            };
        editor.Caption.Value = "Saving";
        Until(() => transport.Close != null);
        transport.RequestClose();
        Until(() => decisions == 1);
        Check(transport.Close == null && !transport.Calls.Contains("allowClose"));
        saving.SetResult(false);
        Until(() => transport.Close != null);
        transport.RequestClose();
        Until(() => transport.Close != null);
        Check(!transport.Calls.Contains("allowClose"));
        transport.RequestClose();
        Until(() => transport.Calls.Contains("allowClose"));
        Check(decisions == 3 && transport.Close == null);
        lifetime.Cancel();
        ui.Drain();
    }
}
