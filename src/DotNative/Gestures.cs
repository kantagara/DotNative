using System.Numerics;

namespace DotNative;

/// <summary>Phase of a continuous gesture (long press, pan, pinch, rotation).</summary>
public enum GestureState : byte
{
    Began = 1,
    Changed = 2,
    Ended = 3,
    Cancelled = 4,
}

/// <summary>Swipe directions; combine flags to subscribe to several.</summary>
[Flags]
public enum SwipeDirection : byte
{
    None = 0,
    Right = 1,
    Left = 2,
    Up = 4,
    Down = 8,
    Horizontal = Right | Left,
    Vertical = Up | Down,
    All = Horizontal | Vertical,
}

/// <summary>Axis a pan recognizer claims. A constrained pan lets an enclosing
/// scroll view keep the other axis.</summary>
public enum PanAxis : byte
{
    Free = 0,
    Horizontal = 1,
    Vertical = 2,
}

/// <summary>Locations are logical units in the node's own coordinate space.</summary>
public readonly record struct TapGesture(int Count, Vector2 Location);

public readonly record struct LongPressGesture(GestureState State, Vector2 Location);

/// <summary>Translation is cumulative since <see cref="GestureState.Began"/>;
/// velocity is in logical units per second.</summary>
public readonly record struct PanGesture(
    GestureState State,
    Vector2 Translation,
    Vector2 Velocity,
    Vector2 Location
);

/// <summary>Scale is cumulative (1 at the start); velocity is scale per second.</summary>
public readonly record struct PinchGesture(
    GestureState State,
    float Scale,
    float Velocity,
    Vector2 Location
);

/// <summary>Rotation is cumulative radians, clockwise positive; velocity is radians per second.</summary>
public readonly record struct RotationGesture(
    GestureState State,
    float Radians,
    float Velocity,
    Vector2 Location
);

public readonly record struct SwipeGesture(SwipeDirection Direction, Vector2 Location);

/// <summary>A button revealed by swiping a list row. Destructive actions are
/// also invoked by a full swipe when they are first on their edge.</summary>
public sealed record SwipeAction
{
    public string Title { get; }
    public Action OnInvoked { get; }
    public Color Background { get; init; } = new(142, 142, 147);
    public Color Foreground { get; init; } = Color.White;
    public bool IsDestructive { get; init; }

    public SwipeAction(string title, Action onInvoked)
    {
        ArgumentNullException.ThrowIfNull(title);
        int bytes = System.Text.Encoding.UTF8.GetByteCount(title);
        if (string.IsNullOrWhiteSpace(title) || bytes > 128 || title.Contains('\0'))
            throw new ArgumentException(
                "Swipe action titles must be 1-128 UTF-8 bytes and not blank.",
                nameof(title)
            );
        Title = title;
        OnInvoked = onInvoked ?? throw new ArgumentNullException(nameof(onInvoked));
    }

    public static SwipeAction Delete(Action onInvoked, string title = "Delete") =>
        new(title, onInvoked) { Background = Color.Red, IsDestructive = true };

    internal bool SameWire(SwipeAction other) =>
        Title == other.Title
        && Background == other.Background
        && Foreground == other.Foreground
        && IsDestructive == other.IsDestructive;
}

internal sealed record SwipeActionSet(SwipeAction[] Leading, SwipeAction[] Trailing)
{
    internal static bool SameWire(SwipeActionSet? a, SwipeActionSet? b)
    {
        if (ReferenceEquals(a, b))
            return true;
        var (al, at) = (a?.Leading ?? [], a?.Trailing ?? []);
        var (bl, bt) = (b?.Leading ?? [], b?.Trailing ?? []);
        return al.Length == bl.Length
            && at.Length == bt.Length
            && al.Zip(bl).All(p => p.First.SameWire(p.Second))
            && at.Zip(bt).All(p => p.First.SameWire(p.Second));
    }
}

/// <summary>Wire configuration of opcode 60. Only subscribed recognizers are installed.</summary>
internal readonly record struct GestureConfig(
    byte Mask,
    byte TapCount,
    float LongPressSeconds,
    PanAxis Axis,
    SwipeDirection Swipe,
    byte Flags
)
{
    internal const byte Tap = 1,
        LongPress = 2,
        Pan = 4,
        Pinch = 8,
        Rotation = 16,
        SwipeBit = 32,
        Context = 64;
    internal static GestureConfig Default => new(0, 1, 0.5f, PanAxis.Free, SwipeDirection.None, 0);
}

internal sealed record GestureHandlers
{
    internal Action? ContextRequested { get; init; }
    internal Action<TapGesture>? Tap { get; init; }
    internal int TapCount { get; init; } = 1;
    internal Action<LongPressGesture>? LongPress { get; init; }
    internal float LongPressSeconds { get; init; } = 0.5f;
    internal Action<PanGesture>? Pan { get; init; }
    internal PanAxis Axis { get; init; }
    internal bool Simultaneous { get; init; }
    internal Action<PinchGesture>? Pinch { get; init; }
    internal Action<RotationGesture>? Rotation { get; init; }
    internal (SwipeDirection Directions, Action<SwipeGesture> Handler)[] Swipes { get; init; } = [];

    internal GestureConfig Config
    {
        get
        {
            byte mask = 0;
            if (ContextRequested is not null)
                mask |= GestureConfig.Context;
            if (Tap is not null)
                mask |= GestureConfig.Tap;
            if (LongPress is not null)
                mask |= GestureConfig.LongPress;
            if (Pan is not null)
                mask |= GestureConfig.Pan;
            if (Pinch is not null)
                mask |= GestureConfig.Pinch;
            if (Rotation is not null)
                mask |= GestureConfig.Rotation;
            var swipe = SwipeDirection.None;
            foreach (var entry in Swipes)
                swipe |= entry.Directions;
            if (swipe != SwipeDirection.None)
                mask |= GestureConfig.SwipeBit;
            return new(
                mask,
                (byte)(Tap is null ? 1 : TapCount),
                LongPress is null ? 0.5f : LongPressSeconds,
                Pan is null ? PanAxis.Free : Axis,
                swipe,
                Pan is not null && Simultaneous ? (byte)1 : (byte)0
            );
        }
    }
}

/// <summary>
/// Native gesture recognizers attachable to any node. Only subscribed
/// recognizers are installed. Continuous "changed" reports are coalesced by the
/// native event queue; began/ended/cancelled phases are never dropped.
/// </summary>
public static class GestureExtensions
{
    /// <summary>Handle a desktop secondary click or keyboard context request.</summary>
    public static T OnContextRequested<T>(this T node, Action handler)
        where T : Node
    {
        ArgumentNullException.ThrowIfNull(handler);
        return With(node, g => g with { ContextRequested = handler });
    }

    private static T With<T>(T node, Func<GestureHandlers, GestureHandlers> change)
        where T : Node
    {
        ArgumentNullException.ThrowIfNull(node);
        return (T)(node with { GestureHandlers = change(node.GestureHandlers ?? new()) });
    }

    public static T OnTap<T>(this T node, Action handler, int count = 1)
        where T : Node
    {
        ArgumentNullException.ThrowIfNull(handler);
        return node.OnTap(_ => handler(), count);
    }

    /// <summary>Recognizes <paramref name="count"/> taps (1-3).</summary>
    public static T OnTap<T>(this T node, Action<TapGesture> handler, int count = 1)
        where T : Node
    {
        ArgumentNullException.ThrowIfNull(handler);
        if (count is < 1 or > 3)
            throw new ArgumentOutOfRangeException(nameof(count));
        return With(node, g => g with { Tap = handler, TapCount = count });
    }

    public static T OnLongPress<T>(this T node, Action handler, TimeSpan? minimumDuration = null)
        where T : Node
    {
        ArgumentNullException.ThrowIfNull(handler);
        return node.OnLongPress(
            e =>
            {
                if (e.State == GestureState.Began)
                    handler();
            },
            minimumDuration
        );
    }

    /// <summary>Began fires once the press is held for the duration (default 0.5 s, 0.1-10 s).</summary>
    public static T OnLongPress<T>(
        this T node,
        Action<LongPressGesture> handler,
        TimeSpan? minimumDuration = null
    )
        where T : Node
    {
        ArgumentNullException.ThrowIfNull(handler);
        var seconds = (float)(minimumDuration ?? TimeSpan.FromSeconds(0.5)).TotalSeconds;
        if (!float.IsFinite(seconds) || seconds < 0.1f || seconds > 10)
            throw new ArgumentOutOfRangeException(nameof(minimumDuration));
        return With(node, g => g with { LongPress = handler, LongPressSeconds = seconds });
    }

    /// <summary>
    /// Pan/drag. A <see cref="PanAxis.Horizontal"/> or <see cref="PanAxis.Vertical"/>
    /// pan only begins when movement is dominant on that axis, so an enclosing
    /// scroll view keeps scrolling on the other axis. <paramref name="simultaneousWithScroll"/>
    /// lets both run at once (e.g. parallax effects).
    /// </summary>
    public static T OnPan<T>(
        this T node,
        Action<PanGesture> handler,
        PanAxis axis = PanAxis.Free,
        bool simultaneousWithScroll = false
    )
        where T : Node
    {
        ArgumentNullException.ThrowIfNull(handler);
        if (!Enum.IsDefined(axis))
            throw new ArgumentOutOfRangeException(nameof(axis));
        return With(
            node,
            g => g with { Pan = handler, Axis = axis, Simultaneous = simultaneousWithScroll }
        );
    }

    public static T OnPinch<T>(this T node, Action<PinchGesture> handler)
        where T : Node
    {
        ArgumentNullException.ThrowIfNull(handler);
        return With(node, g => g with { Pinch = handler });
    }

    public static T OnRotate<T>(this T node, Action<RotationGesture> handler)
        where T : Node
    {
        ArgumentNullException.ThrowIfNull(handler);
        return With(node, g => g with { Rotation = handler });
    }

    /// <summary>Swipe in any of <paramref name="directions"/>. Repeated calls add handlers.</summary>
    public static T OnSwipe<T>(this T node, SwipeDirection directions, Action<SwipeGesture> handler)
        where T : Node
    {
        ArgumentNullException.ThrowIfNull(handler);
        if (directions == SwipeDirection.None || ((byte)directions & ~15) != 0)
            throw new ArgumentOutOfRangeException(nameof(directions));
        return With(node, g => g with { Swipes = [.. g.Swipes, (directions, handler)] });
    }

    public static T OnSwipe<T>(this T node, SwipeDirection directions, Action handler)
        where T : Node
    {
        ArgumentNullException.ThrowIfNull(handler);
        return node.OnSwipe(directions, _ => handler());
    }

    /// <summary>Removes every gesture recognizer from the node.</summary>
    public static T ClearGestures<T>(this T node)
        where T : Node
    {
        ArgumentNullException.ThrowIfNull(node);
        return (T)(node with { GestureHandlers = null });
    }

    /// <summary>
    /// Buttons revealed by swiping the node horizontally (typically a list row):
    /// leading actions appear when swiping right, trailing when swiping left.
    /// At most three per edge. iOS and Android present them natively; other
    /// platforms ignore them.
    /// </summary>
    public static T SwipeActions<T>(
        this T node,
        IReadOnlyList<SwipeAction>? leading = null,
        IReadOnlyList<SwipeAction>? trailing = null
    )
        where T : Node
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node is ScrollView)
            throw new ArgumentException("Swipe actions belong on list rows, not the ScrollView.");
        var l = leading?.ToArray() ?? [];
        var t = trailing?.ToArray() ?? [];
        if (l.Length > 3 || t.Length > 3)
            throw new ArgumentOutOfRangeException(
                nameof(leading),
                "At most three swipe actions per edge."
            );
        foreach (var action in l.Concat(t))
            ArgumentNullException.ThrowIfNull(action);
        return (T)(
            node with
            {
                SwipeActionSet = l.Length + t.Length == 0 ? null : new SwipeActionSet(l, t),
            }
        );
    }
}
