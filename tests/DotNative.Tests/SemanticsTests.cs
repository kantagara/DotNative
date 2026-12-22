using System.Buffers.Binary;
using System.Text;
using DotNative;

internal static class SemanticsTests
{
    public static void Run()
    {
        RequestsDuringFlush();
        var dispatcher = new Dispatcher();
        var native = new NativeModel();
        Model = native;
        var hint = new State<string>("Starts");
        var disabled = new State<bool>(false);
        var grouped = new State<bool>(true);
        var archived = 0;
        var generation = new State<int>(0);
        int activations = 0,
            increments = 0,
            decrements = 0,
            clicks = 0;
        bool? focused = null;
        var target = new AccessibilityFocusTarget();
        var detached = new AccessibilityFocusTarget();
        using var host = new RenderHost(
            new Factory(() =>
            {
                var round = generation.Value;
                return new VStack(
                    new Text("Title").AccessibilityHeading(2),
                    new Button("Go", () => clicks++) { AccessibilityLabel = "Go now" }
                        .Semantics(hint: hint.Value)
                        .AccessibilityFocusTarget(target),
                    new VStack(new Text("Inbox"), new Text("3 unread"))
                        .AccessibilityGroup(grouped.Value)
                        .Semantics(role: AccessibilityRole.Button, disabled: disabled.Value)
                        .OnAccessibilityActivate(() => activations++)
                        .AccessibilityAdjustable(() => increments++, () => decrements++)
                        .OnAccessibilityFocusChanged(value => focused = value)
                        .AccessibilityAction("Archive", () => archived = 1 + round)
                        .AccessibilityAction("Delete", () => archived = -1),
                    new Text("Ordered").AccessibilitySortKey(-1).AccessibilityLiveRegion(),
                    new Text("Secret").AccessibilityHidden()
                );
            }),
            dispatcher,
            native
        );
        host.RenderNow();
        uint heading = native.Find("Title"),
            button = native.Find("Go"),
            card = native.Nodes.Single(n => n.Value.Kind == 1 && n.Value.Children.Count == 2).Key,
            ordered = native.Find("Ordered"),
            secret = native.Find("Secret"),
            inbox = native.Find("Inbox");
        Check(Role(heading) == 2 && Field(heading, 1) == 2);
        Check(Strings(button) is ["Go now", "Starts", ""]);
        Check(Role(card) == 1 && (Flags(card) & 16) != 0 && (Flags(card) & 2) == 0);
        Check(
            (Flags(ordered) & 32) != 0
                && BinaryPrimitives.ReadSingleLittleEndian(
                    native.Nodes[ordered].Semantics.AsSpan(6)
                ) == -1
                && Field(ordered, 5) == 1
        );
        Check(Flags(secret) == 8);
        Check(native.Nodes[inbox].Semantics.Length == 0, "default semantics are not sent");
        var cardActions = native.Nodes[card].AccessibilityActions;
        Check(cardActions[0] == 7 && cardActions[1] == 2);
        Check(GetHost(host).Count == 5);

        // Rebuilding with equal values (fresh delegates) sends nothing.
        foreach (var node in native.Nodes.Values)
            (node.Semantics, node.AccessibilityActions) = ([], []);
        generation.Value = 1;
        dispatcher.Drain();
        Check(
            native.Nodes.Values.All(n =>
                n.Semantics.Length == 0 && n.AccessibilityActions.Length == 0
            )
        );

        // The newest handler runs even though the wire did not change.
        host.DispatchInput(card, NativeEventKind.AccessibilityCustomAction, 0, "Archive");
        dispatcher.Drain();
        Check(archived == 2);
        // A stale index is resolved by name; unknown names are ignored.
        host.DispatchInput(card, NativeEventKind.AccessibilityCustomAction, 0, "Delete");
        host.DispatchInput(card, NativeEventKind.AccessibilityCustomAction, 1, "Missing");
        dispatcher.Drain();
        Check(archived == -1);
        host.DispatchInput(card, NativeEventKind.AccessibilityActivate, 0, "");
        host.DispatchInput(card, NativeEventKind.AccessibilityIncrement, 0, "");
        host.DispatchInput(card, NativeEventKind.AccessibilityDecrement, 0, "");
        host.DispatchInput(card, NativeEventKind.AccessibilityFocusChanged, 1, "");
        host.DispatchInput(card, NativeEventKind.AccessibilityFocusChanged, 2, "");
        dispatcher.Drain();
        Check(activations == 1 && increments == 1 && decrements == 1 && focused == true);
        // Buttons without an activation handler fall back to their click action.
        host.DispatchInput(button, NativeEventKind.AccessibilityActivate, 0, "");
        dispatcher.Drain();
        Check(clicks == 1);

        // Semantically disabled nodes reject actions but still report focus.
        disabled.Value = true;
        dispatcher.Drain();
        Check((Flags(card) & 2) != 0);
        host.DispatchInput(card, NativeEventKind.AccessibilityActivate, 0, "");
        host.DispatchInput(card, NativeEventKind.AccessibilityFocusChanged, 0, "");
        dispatcher.Drain();
        Check(activations == 1 && focused == false);

        // Changed fields are resent; resets send the default record.
        hint.Value = "Starts now";
        grouped.Value = false;
        dispatcher.Drain();
        Check(Strings(button) is ["Go now", "Starts now", ""] && (Flags(card) & 16) == 0);

        // Announcements and focus requests ride the next commit, in order.
        host.Announce("Saved", AccessibilityLiveRegion.Assertive);
        host.Announce("Synced");
        host.MoveAccessibilityFocus(target);
        host.MoveAccessibilityFocus(detached);
        Check(native.Announcements.Count == 0);
        dispatcher.Drain();
        Check(
            native.Announcements.SequenceEqual([(0u, true, "Saved"), (0u, false, "Synced")])
                && native.AccessibilityFocus.SequenceEqual([button])
        );
        dispatcher.Drain();
        host.RenderNow();
        Check(native.Announcements.Count == 2 && native.AccessibilityFocus.Count == 1);

        Reject(() => host.Announce(" "));
        Reject(() => host.Announce("Off", AccessibilityLiveRegion.Off));
        Reject(() => new Text("x").AccessibilityHeading(7));
        Reject(() => new Text("x").Semantics(headingLevel: 2));
        Reject(() => new Text("x").Semantics(label: "a\0b"));
        Reject(() => new Text("x").Semantics(hint: new string('x', 4097)));
        Reject(() => new Text("x").AccessibilitySortKey(float.NaN));
        Reject(() =>
            new Text("x").AccessibilityAction("A", () => { }).AccessibilityAction("A", () => { })
        );
        Reject(() => new Text("x").AccessibilityAction(" ", () => { }));
        Reject(() => new CommandBuffer().SetAccessibilityActions(1, 8, []));
        Reject(() => new AccessibilityService().Announce("No host"));

        // Writer layout is stable: id, six bytes, f32 key, three strings.
        var buffer = new CommandBuffer();
        buffer.SetAccessibilitySemantics(
            7,
            "Ok",
            new AccessibilitySemantics
            {
                Role = AccessibilityRole.Checkbox,
                Checked = AccessibilityCheckedState.Mixed,
                Expanded = AccessibilityExpandedState.Collapsed,
                IsSelected = true,
                IsBusy = true,
                LiveRegion = AccessibilityLiveRegion.Assertive,
                SortKey = 2,
            }
        );
        var payload = buffer.WrittenSpan[21..].ToArray();
        Check(buffer.WrittenSpan[16] == 50 && payload.Length == 28);
        Check(payload[4..10].SequenceEqual(new byte[] { 6, 0, 3, 1, 1 | 4 | 32, 2 }));
        Check(Encoding.UTF8.GetString(payload, 18, 2) == "Ok");
    }

    private sealed class CallbackTransport(NativeModel model) : ICommandTransport
    {
        public Action? DuringFlush;

        public void Flush(ReadOnlySpan<byte> commands)
        {
            model.Flush(commands);
            var callback = DuringFlush;
            DuringFlush = null;
            callback?.Invoke();
        }
    }

    private static void RequestsDuringFlush()
    {
        var dispatcher = new Dispatcher();
        var native = new NativeModel();
        var transport = new CallbackTransport(native);
        var target = new AccessibilityFocusTarget();
        using var host = new RenderHost(
            new Factory(() => new Text("Status").AccessibilityFocusTarget(target)),
            dispatcher,
            transport
        );
        host.RenderNow();
        for (int i = 0; i < 32; i++)
            host.Announce($"Message {i}");
        host.MoveAccessibilityFocus(target);
        transport.DuringFlush = () =>
        {
            host.Announce("Next frame");
            host.MoveAccessibilityFocus(target);
            host.MoveAccessibilityFocus(target);
        };
        dispatcher.Drain();
        Check(native.Announcements.Count == 33 && native.Announcements[^1].Text == "Next frame");
        Check(native.AccessibilityFocus.SequenceEqual([native.Root, native.Root]));
    }

    private static IReadOnlyDictionary<uint, AccessibilitySemantics> GetHost(RenderHost host) =>
        host.GetAccessibilitySemantics();

    private static byte Role(uint id) => Model!.Nodes[id].Semantics[0];

    private static byte Field(uint id, int index) => Model!.Nodes[id].Semantics[index];

    private static byte Flags(uint id) => Model!.Nodes[id].Semantics[4];

    private static string[] Strings(uint id)
    {
        var bytes = Model!.Nodes[id].Semantics;
        var result = new string[3];
        int offset = 10;
        for (int i = 0; i < 3; i++)
        {
            int length = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset));
            result[i] = Encoding.UTF8.GetString(bytes, offset + 4, length);
            offset += 4 + length;
        }
        return result;
    }

    private static NativeModel? Model;

    private static void Check(
        bool value,
        string message = "Accessibility semantics contract failed"
    )
    {
        if (!value)
            throw new Exception(message);
    }

    private static void Reject(Action action)
    {
        try
        {
            action();
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException)
        {
            return;
        }
        throw new Exception("Invalid accessibility input accepted.");
    }
}
