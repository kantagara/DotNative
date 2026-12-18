using System.Text;

namespace DotNative;

/// <summary>Semantic role exposed to screen readers. Wire values are stable (opcode 50).</summary>
public enum AccessibilityRole : byte
{
    /// <summary>Platform default for the node kind.</summary>
    Auto = 0,
    Button = 1,
    Header = 2,
    Link = 3,
    Image = 4,
    Text = 5,
    Checkbox = 6,
    Switch = 7,
    RadioButton = 8,

    /// <summary>Adjustable value; pair with increment/decrement handlers.</summary>
    Slider = 9,
    Tab = 10,
    List = 11,
    ListItem = 12,
    ProgressBar = 13,
    Alert = 14,

    /// <summary>Presentational: the node itself is not exposed (its children are on most platforms).</summary>
    None = 15,
}

public enum AccessibilityCheckedState : byte
{
    NotCheckable = 0,
    Unchecked = 1,
    Checked = 2,
    Mixed = 3,
}

public enum AccessibilityExpandedState : byte
{
    NotExpandable = 0,
    Collapsed = 1,
    Expanded = 2,
}

/// <summary>Live-region politeness; also the priority of programmatic announcements.</summary>
public enum AccessibilityLiveRegion : byte
{
    Off = 0,
    Polite = 1,
    Assertive = 2,
}

/// <summary>
/// Retained screen-reader semantics for a node. The spoken label remains
/// <see cref="Node.AccessibilityLabel"/>; everything else is described here.
/// </summary>
public sealed record AccessibilitySemantics
{
    public static AccessibilitySemantics Default { get; } = new();

    public AccessibilityRole Role { get; init; }

    /// <summary>1–6 for <see cref="AccessibilityRole.Header"/>; 0 means unspecified.</summary>
    public int HeadingLevel { get; init; }
    public string Hint { get; init; } = "";

    /// <summary>Spoken value, for example "3 of 10" or "50 percent".</summary>
    public string Value { get; init; } = "";
    public bool IsSelected { get; init; }
    public AccessibilityCheckedState Checked { get; init; }
    public AccessibilityExpandedState Expanded { get; init; }

    /// <summary>Semantically disabled; native controls also follow <see cref="Node.IsEnabled"/>.</summary>
    public bool IsDisabled { get; init; }
    public bool IsBusy { get; init; }

    /// <summary>Hides the node and its whole subtree from assistive technology.</summary>
    public bool IsHidden { get; init; }

    /// <summary>Presents a container as one element whose label merges descendant text.</summary>
    public bool MergesDescendants { get; init; }

    /// <summary>Traversal order among siblings; unkeyed siblings sort as 0.</summary>
    public float? SortKey { get; init; }
    public AccessibilityLiveRegion LiveRegion { get; init; }

    internal const int MaximumTextBytes = 4096;

    internal void Validate()
    {
        if (!Enum.IsDefined(Role))
            throw new ArgumentOutOfRangeException(nameof(Role));
        if (HeadingLevel is < 0 or > 6 || HeadingLevel != 0 && Role != AccessibilityRole.Header)
            throw new ArgumentOutOfRangeException(
                nameof(HeadingLevel),
                "Heading levels are 1–6 and require the Header role."
            );
        if (!Enum.IsDefined(Checked))
            throw new ArgumentOutOfRangeException(nameof(Checked));
        if (!Enum.IsDefined(Expanded))
            throw new ArgumentOutOfRangeException(nameof(Expanded));
        if (!Enum.IsDefined(LiveRegion))
            throw new ArgumentOutOfRangeException(nameof(LiveRegion));
        if (SortKey is { } key && !float.IsFinite(key))
            throw new ArgumentOutOfRangeException(nameof(SortKey));
        ValidateText(Hint, nameof(Hint));
        ValidateText(Value, nameof(Value));
    }

    internal static void ValidateText(string? value, string name, int maximum = MaximumTextBytes)
    {
        ArgumentNullException.ThrowIfNull(value, name);
        if (value.Contains('\0') || Encoding.UTF8.GetByteCount(value) > maximum)
            throw new ArgumentException(
                $"Accessibility text must be at most {maximum} UTF-8 bytes without NUL.",
                name
            );
    }
}

/// <summary>Retained accessibility actions. Only names and flags cross the wire.</summary>
internal sealed record AccessibilityActionSet(
    Action? OnActivate,
    Action? OnIncrement,
    Action? OnDecrement,
    (string Name, Action Handler)[] Custom,
    Action<bool>? OnFocusChanged
)
{
    public static AccessibilityActionSet Empty { get; } = new(null, null, null, [], null);

    public byte StandardFlags =>
        (byte)(
            (OnActivate is null ? 0 : 1)
            | (OnIncrement is null ? 0 : 2)
            | (OnDecrement is null ? 0 : 4)
        );

    public bool IsEmpty => StandardFlags == 0 && Custom.Length == 0 && OnFocusChanged is null;

    /// <summary>Wire equality ignores delegate identity: handlers are refreshed on commit.</summary>
    public bool SameWire(AccessibilityActionSet other) =>
        StandardFlags == other.StandardFlags
        && Custom.Select(a => a.Name).SequenceEqual(other.Custom.Select(a => a.Name));
}

/// <summary>Identifies a mounted node for <see cref="IAccessibilityService.MoveFocus"/>.</summary>
public sealed class AccessibilityFocusTarget;

/// <summary>Screen-reader announcements and accessibility focus for the running application.</summary>
public interface IAccessibilityService
{
    /// <summary>Speak <paramref name="message"/>; Assertive interrupts current speech.</summary>
    void Announce(
        string message,
        AccessibilityLiveRegion priority = AccessibilityLiveRegion.Polite
    );

    /// <summary>Move the screen-reader cursor to the node tagged with <paramref name="target"/> at the next commit.</summary>
    void MoveFocus(AccessibilityFocusTarget target);
}

internal sealed class AccessibilityService : IAccessibilityService
{
    internal RenderHost? Host { get; set; }

    public void Announce(
        string message,
        AccessibilityLiveRegion priority = AccessibilityLiveRegion.Polite
    ) =>
        (Host ?? throw new InvalidOperationException("The application is not running.")).Announce(
            message,
            priority
        );

    public void MoveFocus(AccessibilityFocusTarget target) =>
        (
            Host ?? throw new InvalidOperationException("The application is not running.")
        ).MoveAccessibilityFocus(target);
}

public static class AccessibilityModifiers
{
    /// <summary>
    /// Merge semantic fields into the node. Omitted arguments keep their current values;
    /// <paramref name="label"/> sets <see cref="Node.AccessibilityLabel"/>.
    /// </summary>
    public static T Semantics<T>(
        this T node,
        AccessibilityRole? role = null,
        string? label = null,
        string? hint = null,
        string? value = null,
        int? headingLevel = null,
        bool? selected = null,
        AccessibilityCheckedState? isChecked = null,
        AccessibilityExpandedState? expanded = null,
        bool? disabled = null,
        bool? busy = null,
        AccessibilityLiveRegion? liveRegion = null,
        float? sortKey = null
    )
        where T : Node
    {
        ArgumentNullException.ThrowIfNull(node);
        var current = node.AccessibilitySemantics;
        var next = current with
        {
            Role = role ?? current.Role,
            Hint = hint ?? current.Hint,
            Value = value ?? current.Value,
            HeadingLevel =
                headingLevel
                ?? (
                    role is { } newRole && newRole != AccessibilityRole.Header
                        ? 0
                        : current.HeadingLevel
                ),
            IsSelected = selected ?? current.IsSelected,
            Checked = isChecked ?? current.Checked,
            Expanded = expanded ?? current.Expanded,
            IsDisabled = disabled ?? current.IsDisabled,
            IsBusy = busy ?? current.IsBusy,
            LiveRegion = liveRegion ?? current.LiveRegion,
            SortKey = sortKey ?? current.SortKey,
        };
        if (label is not null)
            AccessibilitySemantics.ValidateText(label, nameof(label));
        return node.WithSemantics(next, label ?? node.AccessibilityLabel);
    }

    /// <summary>Replace all semantics at once.</summary>
    public static T Semantics<T>(this T node, AccessibilitySemantics semantics)
        where T : Node
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(semantics);
        return node.WithSemantics(semantics, node.AccessibilityLabel);
    }

    public static T AccessibilityHeading<T>(this T node, int level = 1)
        where T : Node => node.Semantics(role: AccessibilityRole.Header, headingLevel: level);

    public static T AccessibilityHidden<T>(this T node, bool hidden = true)
        where T : Node =>
        node.WithSemantics(node.AccessibilitySemantics with { IsHidden = hidden });

    /// <summary>Present this container as one element (for example a tappable card).</summary>
    public static T AccessibilityGroup<T>(this T node, bool merge = true)
        where T : Node =>
        node.WithSemantics(node.AccessibilitySemantics with { MergesDescendants = merge });

    public static T AccessibilitySortKey<T>(this T node, float? sortKey)
        where T : Node =>
        node.WithSemantics(node.AccessibilitySemantics with { SortKey = sortKey });

    public static T AccessibilityLiveRegion<T>(
        this T node,
        AccessibilityLiveRegion politeness = DotNative.AccessibilityLiveRegion.Polite
    )
        where T : Node =>
        node.WithSemantics(node.AccessibilitySemantics with { LiveRegion = politeness });

    /// <summary>Add a named custom action (VoiceOver rotor, TalkBack actions menu).</summary>
    public static T AccessibilityAction<T>(this T node, string name, Action handler)
        where T : Node
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(handler);
        AccessibilitySemantics.ValidateText(name, nameof(name), 256);
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Action names must not be blank.", nameof(name));
        var actions = node.AccessibilityActions;
        if (actions.Custom.Any(a => a.Name == name))
            throw new ArgumentException($"Duplicate accessibility action '{name}'.", nameof(name));
        if (actions.Custom.Length >= 32)
            throw new ArgumentException("At most 32 custom accessibility actions are supported.");
        return (T)(
            node with
            {
                AccessibilityActions = actions with
                {
                    Custom = [.. actions.Custom, (name, handler)],
                },
            }
        );
    }

    /// <summary>Screen-reader activation (double tap / VO-Space). Buttons fall back to their click handler.</summary>
    public static T OnAccessibilityActivate<T>(this T node, Action handler)
        where T : Node
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(handler);
        return (T)(
            node with
            {
                AccessibilityActions = node.AccessibilityActions with { OnActivate = handler },
            }
        );
    }

    /// <summary>Adjustable element: swipe up/down (iOS), volume keys/actions (Android), VO-arrows (macOS).</summary>
    public static T AccessibilityAdjustable<T>(this T node, Action increment, Action decrement)
        where T : Node
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(increment);
        ArgumentNullException.ThrowIfNull(decrement);
        return (T)(
            node with
            {
                AccessibilityActions = node.AccessibilityActions with
                {
                    OnIncrement = increment,
                    OnDecrement = decrement,
                },
            }
        );
    }

    /// <summary>Notified when the screen-reader cursor enters (true) or leaves (false) the node.</summary>
    public static T OnAccessibilityFocusChanged<T>(this T node, Action<bool> handler)
        where T : Node
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(handler);
        return (T)(
            node with
            {
                AccessibilityActions = node.AccessibilityActions with { OnFocusChanged = handler },
            }
        );
    }

    /// <summary>Tag the node so <see cref="IAccessibilityService.MoveFocus"/> can address it.</summary>
    public static T AccessibilityFocusTarget<T>(this T node, AccessibilityFocusTarget target)
        where T : Node
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(target);
        return (T)(node with { AccessibilityTarget = target });
    }

    private static T WithSemantics<T>(
        this T node,
        AccessibilitySemantics semantics,
        string? label = null
    )
        where T : Node
    {
        ArgumentNullException.ThrowIfNull(node);
        semantics.Validate();
        return (T)(
            node with
            {
                AccessibilitySemantics = semantics,
                AccessibilityLabel = label ?? node.AccessibilityLabel,
            }
        );
    }
}
