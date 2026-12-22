using System.Globalization;

namespace DotNative;

// Gesture recognizers (opcode 60), pull-to-refresh (61) and swipe actions (62);
// native events 40-46.
public sealed partial class RenderHost
{
    private readonly record struct RefreshWire(bool Enabled, bool Refreshing, uint Revision);

    // Committed descriptions with gesture handlers, swipe actions or OnRefresh.
    private readonly Dictionary<uint, Node> _gestureTargets = [];

    // Refresh state as committed natively, and the copy staged by the current render.
    private Dictionary<uint, RefreshWire> _sentRefresh = [];
    private Dictionary<uint, RefreshWire> _pendingRefresh = [];

    // Managed refresh tasks in flight, and per-node completion revisions.
    private readonly HashSet<uint> _refreshing = [];
    private readonly Dictionary<uint, uint> _refreshRevisions = [];

    private void BeginGestureTransaction() => _pendingRefresh = new(_sentRefresh);

    private void AbortGestureTransaction() => _pendingRefresh = [];

    private void ApplyGestureUpdates(uint id, Node node, Node? old)
    {
        var config = node.GestureHandlers?.Config ?? GestureConfig.Default;
        var previous = old?.GestureHandlers?.Config ?? GestureConfig.Default;
        if (config != previous)
            _buffer.SetGestures(id, config);
        if (!SwipeActionSet.SameWire(node.SwipeActionSet, old?.SwipeActionSet))
            _buffer.SetSwipeActions(
                id,
                node.SwipeActionSet?.Leading ?? [],
                node.SwipeActionSet?.Trailing ?? []
            );
        if (node is ScrollView scroll)
        {
            var wire = new RefreshWire(
                scroll.OnRefresh is not null,
                scroll.OnRefresh is not null && _refreshing.Contains(id),
                _refreshRevisions.GetValueOrDefault(id)
            );
            if (_pendingRefresh.GetValueOrDefault(id) != wire)
            {
                _buffer.SetRefresh(id, wire.Enabled, wire.Refreshing, wire.Revision);
                _pendingRefresh[id] = wire;
            }
        }
    }

    private void CommitGestures(List<Snapshot> obsolete, List<Snapshot> updates)
    {
        _sentRefresh = _pendingRefresh;
        _pendingRefresh = [];
        foreach (var removed in obsolete)
        foreach (var snapshot in Enumerate(removed))
        {
            _gestureTargets.Remove(snapshot.Id);
            _sentRefresh.Remove(snapshot.Id);
            _refreshing.Remove(snapshot.Id);
            _refreshRevisions.Remove(snapshot.Id);
        }
        foreach (var snapshot in updates)
            if (
                snapshot.Node.GestureHandlers is not null
                || snapshot.Node.SwipeActionSet is not null
                || snapshot.Node is ScrollView { OnRefresh: not null }
            )
                _gestureTargets[snapshot.Id] = snapshot.Node;
            else
                _gestureTargets.Remove(snapshot.Id);
    }

    private void MarkGestureDirty(uint id)
    {
        for (uint current = id; _interactionDirty.Add(current); )
            if (!_parents.TryGetValue(current, out current))
                break;
        ScheduleRender();
    }

    private void DispatchGesture(uint id, NativeEventKind kind, float number, string text)
    {
        if (!_gestureTargets.TryGetValue(id, out var node) || !node.IsEnabled)
        {
            // A native refresh started without a live handler must still end.
            if (kind == NativeEventKind.GestureAction && number == -1)
                CompleteRefresh(id);
            return;
        }
        var handlers = node.GestureHandlers;
        Span<float> v = stackalloc float[6];
        int count = Parse(text, v);
        var state = (GestureState)(byte)number;
        bool phase = number is >= 1 and <= 4 && number == MathF.Truncate(number);
        switch (kind)
        {
            case NativeEventKind.Tap when handlers?.Tap is { } tap && count == 2:
                tap(new((int)number, new(v[0], v[1])));
                break;
            case NativeEventKind.LongPress
                when handlers?.LongPress is { } press && phase && count == 2:
                press(new(state, new(v[0], v[1])));
                break;
            case NativeEventKind.Pan when handlers?.Pan is { } pan && phase && count == 6:
                pan(new(state, new(v[0], v[1]), new(v[2], v[3]), new(v[4], v[5])));
                break;
            case NativeEventKind.Pinch when handlers?.Pinch is { } pinch && phase && count == 4:
                pinch(new(state, v[0], v[1], new(v[2], v[3])));
                break;
            case NativeEventKind.Rotation
                when handlers?.Rotation is { } rotate && phase && count == 4:
                rotate(new(state, v[0], v[1], new(v[2], v[3])));
                break;
            case NativeEventKind.Swipe when handlers is not null && count == 2:
                var direction = (SwipeDirection)(byte)number;
                if (number is not (1 or 2 or 4 or 8))
                    break;
                foreach (var (directions, handler) in handlers.Swipes)
                    if ((directions & direction) != 0)
                        handler(new(direction, new(v[0], v[1])));
                break;
            case NativeEventKind.GestureAction when number == -2 && text.Length == 0:
                handlers?.ContextRequested?.Invoke();
                break;
            case NativeEventKind.GestureAction when number == -1:
                BeginRefresh(id, node as ScrollView);
                break;
            case NativeEventKind.GestureAction when node.SwipeActionSet is { } actions:
                var edge = number >= 16 ? actions.Trailing : actions.Leading;
                var index = number >= 16 ? number - 16 : number;
                if (index >= 0 && index < edge.Length && index == MathF.Truncate(index))
                    edge[(int)index].OnInvoked();
                break;
        }
    }

    private static int Parse(string text, Span<float> values)
    {
        int count = 0;
        foreach (var range in text.AsSpan().Split(','))
        {
            if (
                count == values.Length
                || !float.TryParse(
                    text.AsSpan()[range],
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out var value
                )
                || !float.IsFinite(value)
            )
                return -1;
            values[count++] = value;
        }
        return text.Length == 0 ? 0 : count;
    }

    private void BeginRefresh(uint id, ScrollView? scroll)
    {
        if (_refreshing.Contains(id))
            return;
        if (scroll?.OnRefresh is not { } handler)
        {
            CompleteRefresh(id);
            return;
        }
        _refreshing.Add(id);
        MarkGestureDirty(id);
        Task task;
        try
        {
            task = handler() ?? Task.CompletedTask;
        }
        catch
        {
            CompleteRefresh(id);
            throw;
        }
        if (task.IsCompleted)
        {
            CompleteRefresh(id);
            task.GetAwaiter().GetResult();
            return;
        }
        task.ContinueWith(
            completed =>
            {
                try
                {
                    _dispatcher.Post(() =>
                    {
                        if (_disposed)
                            return;
                        CompleteRefresh(id);
                        // Surface handler failures like any other UI callback.
                        if (completed.IsFaulted)
                            System
                                .Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(
                                    completed.Exception!.InnerException ?? completed.Exception
                                )
                                .Throw();
                    });
                }
                catch (Exception) when (_disposed) { }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default
        );
    }

    // Ends the native control: the bumped revision guarantees a new command even
    // when the managed side never committed "refreshing".
    private void CompleteRefresh(uint id)
    {
        _refreshing.Remove(id);
        _refreshRevisions[id] = unchecked(_refreshRevisions.GetValueOrDefault(id) + 1);
        MarkGestureDirty(id);
    }

    /// <summary>True while a pull-to-refresh task of the mounted ScrollView runs.</summary>
    internal bool IsRefreshing(uint id) => _refreshing.Contains(id);
}
