using System.Buffers.Binary;
using System.Numerics;
using DotNative;

internal static class GestureTests
{
    public static void Run()
    {
        WireAndDispatch();
        SwipeActionsWireAndDispatch();
        RefreshFollowsTaskCompletion();
        Validation();
    }

    private static void WireAndDispatch()
    {
        var dispatcher = new Dispatcher();
        var native = new NativeModel();
        var contexts = 0;
        var taps = new List<TapGesture>();
        var pans = new List<PanGesture>();
        var swipes = new List<SwipeDirection>();
        var pinches = new List<PinchGesture>();
        var subscribed = new State<bool>(true);
        var generation = new State<int>(0);
        using var host = new RenderHost(
            new Factory(() =>
            {
                _ = generation.Value;
                var box = new VStack(new Text("target")).WithKey("box");
                return new VStack(
                    subscribed.Value
                        ? box.OnTap(taps.Add, count: 2)
                            .OnContextRequested(() => contexts++)
                            .OnPan(pans.Add, PanAxis.Horizontal)
                            .OnPinch(pinches.Add)
                            .OnSwipe(SwipeDirection.Left, e => swipes.Add(e.Direction))
                            .OnSwipe(SwipeDirection.Up, e => swipes.Add(e.Direction))
                        : box
                );
            }),
            dispatcher,
            native
        );
        host.RenderNow();
        var id = native.Nodes.Single(n => n.Value.Gestures.Length != 0).Key;
        var g = native.Nodes[id].Gestures;
        Require(g[0] == (1 | 4 | 8 | 32 | 64) && g[1] == 2, "mask/tap count");
        Require(BinaryPrimitives.ReadSingleLittleEndian(g.AsSpan(2)) == 0.5f, "long press default");
        Require(g[6] == 1 && g[7] == (2 | 4) && g[8] == 0, "axis/swipe/flags");

        // Fresh delegates with the same configuration do not resend opcode 60.
        native.Nodes[id].Gestures = [];
        generation.Value++;
        dispatcher.Drain();
        Require(native.Nodes[id].Gestures.Length == 0, "no resend");

        host.DispatchInput(id, NativeEventKind.Tap, 2, "3.5,4");
        Require(taps.Single() == new TapGesture(2, new Vector2(3.5f, 4)), "tap payload");
        host.DispatchInput(id, NativeEventKind.Pan, 1, "0,0,0,0,10,20");
        host.DispatchInput(id, NativeEventKind.Pan, 2, "12,-3,400,-90,22,17");
        host.DispatchInput(id, NativeEventKind.Pan, 3, "12,-3,0,0,22,17");
        Require(pans.Count == 3, "pan phases");
        Require(
            pans[1]
                == new PanGesture(
                    GestureState.Changed,
                    new(12, -3),
                    new(400, -90),
                    new Vector2(22, 17)
                ),
            "pan payload"
        );
        Require(pans[2].State == GestureState.Ended, "pan ended");
        // Malformed or out-of-range native payloads are ignored.
        host.DispatchInput(id, NativeEventKind.Pan, 7, "0,0,0,0,0,0");
        host.DispatchInput(id, NativeEventKind.Pan, 2, "1,2,3");
        host.DispatchInput(id, NativeEventKind.Pinch, 2, "1.5,nope,0,0");
        Require(pans.Count == 3 && pinches.Count == 0, "malformed ignored");
        host.DispatchInput(id, NativeEventKind.Pinch, 2, "1.5,0.25,8,9");
        Require(pinches.Single().Scale == 1.5f && pinches[0].Velocity == 0.25f, "pinch payload");
        host.DispatchInput(id, NativeEventKind.Swipe, 2, "1,1");
        host.DispatchInput(id, NativeEventKind.Swipe, 4, "1,1");
        host.DispatchInput(id, NativeEventKind.Swipe, 1, "1,1");
        host.DispatchInput(id, NativeEventKind.Swipe, 3, "1,1");
        Require(swipes.SequenceEqual([SwipeDirection.Left, SwipeDirection.Up]), "swipe routing");
        // Unsubscribed recognizers are removed natively and stop dispatching.
        host.DispatchInput(id, NativeEventKind.LongPress, 1, "0,0");

        host.DispatchInput(id, NativeEventKind.GestureAction, -2, "unexpected");
        host.DispatchInput(id, NativeEventKind.GestureAction, -2, "");
        Require(contexts == 1, "desktop context event");
        subscribed.Value = false;
        dispatcher.Drain();
        host.DispatchInput(id, NativeEventKind.GestureAction, -2, "");
        Require(contexts == 1, "removed context subscription");
        Require(native.Nodes[id].Gestures[0] == 0, "gestures removed");
        host.DispatchInput(id, NativeEventKind.Tap, 2, "0,0");
        Require(taps.Count == 1, "stale tap ignored");
    }

    private static void SwipeActionsWireAndDispatch()
    {
        var dispatcher = new Dispatcher();
        var native = new NativeModel();
        var log = new List<string>();
        var titles = new State<string>("Delete");
        using var host = new RenderHost(
            new Factory(() =>
                new VStack(
                    new VStack(new Text("row"))
                        .SwipeActions(
                            leading: [new SwipeAction("Pin", () => log.Add("pin"))],
                            trailing:
                            [
                                SwipeAction.Delete(() => log.Add("delete"), titles.Value),
                                new SwipeAction("Flag", () => log.Add("flag"))
                                {
                                    Background = Color.Blue,
                                },
                            ]
                        )
                        .WithKey("row")
                )
            ),
            dispatcher,
            native
        );
        host.RenderNow();
        var row = native.Nodes.Single(n => n.Value.SwipeActions.Length != 0);
        var wire = row.Value.SwipeActions;
        Require(wire[0] == 1 && wire[1] == 2, "counts");
        // Leading "Pin": flags, background, foreground, length, title.
        Require(
            wire[2] == 0 && BinaryPrimitives.ReadUInt32LittleEndian(wire.AsSpan(11)) == 3,
            "pin"
        );
        Require(wire[18] == 1 && wire[19] == 239, "delete is destructive red");
        host.DispatchInput(row.Key, NativeEventKind.GestureAction, 0, "");
        host.DispatchInput(row.Key, NativeEventKind.GestureAction, 16, "");
        host.DispatchInput(row.Key, NativeEventKind.GestureAction, 17, "");
        host.DispatchInput(row.Key, NativeEventKind.GestureAction, 18, "");
        host.DispatchInput(row.Key, NativeEventKind.GestureAction, 1, "");
        host.DispatchInput(row.Key, NativeEventKind.GestureAction, 0.5f, "");
        Require(log.SequenceEqual(["pin", "delete", "flag"]), "action routing");
        int flushes = native.Flushes;
        titles.Value = "Remove";
        dispatcher.Drain();
        Require(native.Flushes == flushes + 1, "title change resends");
        Require(
            System
                .Text.Encoding.UTF8.GetString(native.Nodes[row.Key].SwipeActions)
                .Contains("Remove"),
            "new title"
        );
    }

    private static void RefreshFollowsTaskCompletion()
    {
        var dispatcher = new Dispatcher();
        var native = new NativeModel();
        TaskCompletionSource? pending = null;
        int calls = 0;
        var asynchronous = new State<bool>(true);
        using var host = new RenderHost(
            new Factory(() =>
                new ScrollView(new VStack(new Text("content"))).WithRefresh(() =>
                {
                    calls++;
                    if (!asynchronous.Value)
                        return Task.CompletedTask;
                    pending = new();
                    return pending.Task;
                })
            ),
            dispatcher,
            native
        );
        host.RenderNow();
        var id = native.Nodes.Single(n => n.Value.Kind == 4).Key;
        Require(Refresh(native, id) == (1, 0, 0u), "enabled");
        host.DispatchInput(id, NativeEventKind.GestureAction, -1, "");
        dispatcher.Drain();
        Require(calls == 1 && Refresh(native, id) == (1, 1, 0u), "refreshing");
        Require(host.IsRefreshing(id), "managed state");
        // A second pull while running does not start another task.
        host.DispatchInput(id, NativeEventKind.GestureAction, -1, "");
        Require(calls == 1, "single flight");
        pending!.SetResult();
        SpinWait.SpinUntil(() => dispatcher.Count > 0, 1000);
        dispatcher.Drain();
        Require(Refresh(native, id) == (1, 0, 1u), "ended with new revision");
        // A synchronously completed task still ends the native control.
        asynchronous.Value = false;
        dispatcher.Drain();
        host.DispatchInput(id, NativeEventKind.GestureAction, -1, "");
        dispatcher.Drain();
        Require(calls == 2 && Refresh(native, id) == (1, 0, 2u), "sync completion");
    }

    private static (byte, byte, uint) Refresh(NativeModel native, uint id)
    {
        var wire = native.Nodes[id].Refresh;
        return (wire[0], wire[1], BinaryPrimitives.ReadUInt32LittleEndian(wire.AsSpan(2)));
    }

    private static void Validation()
    {
        var box = new VStack();
        Reject<ArgumentOutOfRangeException>(() => box.OnTap(() => { }, 4));
        Reject<ArgumentOutOfRangeException>(() =>
            box.OnLongPress(() => { }, TimeSpan.FromMilliseconds(10))
        );
        Reject<ArgumentOutOfRangeException>(() => box.OnSwipe(SwipeDirection.None, () => { }));
        Reject<ArgumentOutOfRangeException>(() => box.OnPan(_ => { }, (PanAxis)9));
        Reject<ArgumentException>(() => new SwipeAction(" ", () => { }));
        Reject<ArgumentException>(() => new SwipeAction(new string('x', 129), () => { }));
        var four = Enumerable.Range(0, 4).Select(i => new SwipeAction($"{i}", () => { })).ToArray();
        Reject<ArgumentOutOfRangeException>(() => box.SwipeActions(trailing: four));
        Reject<ArgumentException>(() =>
            new ScrollView(new VStack()).SwipeActions(trailing: [four[0]])
        );
        Reject<ArgumentException>(() => new CommandBuffer().SetRefresh(1, false, true, 0));
        Require(box.OnTap(() => { }).ClearGestures().GestureHandlers is null, "clear");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new Exception("Gesture assertion failed: " + message);
    }

    private static void Reject<T>(Action action)
        where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }
        throw new Exception($"Expected {typeof(T).Name}.");
    }
}
