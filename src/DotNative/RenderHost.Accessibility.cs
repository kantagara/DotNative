namespace DotNative;

public sealed partial class RenderHost
{
    public long AccessibilityRevision { get; private set; }

    /// <summary>Labels from the last successfully committed tree, keyed by stable node identity.</summary>
    public IReadOnlyDictionary<uint, string> GetAccessibilityLabels()
    {
        VerifyUsable();
        return _current is null
            ? new Dictionary<uint, string>()
            : Enumerate(_current)
                .Where(entry => entry.Node.AccessibilityLabel is not null)
                .ToDictionary(entry => entry.Id, entry => entry.Node.AccessibilityLabel!);
    }

    /// <summary>Semantics from the last committed tree, keyed by stable node identity.</summary>
    public IReadOnlyDictionary<uint, AccessibilitySemantics> GetAccessibilitySemantics()
    {
        VerifyUsable();
        return _current is null
            ? new Dictionary<uint, AccessibilitySemantics>()
            : Enumerate(_current)
                .Where(entry => entry.Node.AccessibilitySemantics != AccessibilitySemantics.Default)
                .ToDictionary(entry => entry.Id, entry => entry.Node.AccessibilitySemantics);
    }

    private readonly List<(string Message, bool Assertive)> _announcements = [];
    private readonly List<AccessibilityFocusTarget> _focusRequests = [];
    private int _writtenAnnouncements,
        _writtenFocusRequests;
    private readonly Dictionary<uint, Node> _accessibilityHandlers = [];

    /// <summary>Queue a screen-reader announcement, delivered with the next native commit.</summary>
    public void Announce(
        string message,
        AccessibilityLiveRegion priority = AccessibilityLiveRegion.Polite
    )
    {
        VerifyThread();
        ObjectDisposedException.ThrowIf(_disposed, this);
        AccessibilitySemantics.ValidateText(message, nameof(message));
        if (string.IsNullOrWhiteSpace(message))
            throw new ArgumentException("Announcements must not be blank.", nameof(message));
        if (priority == AccessibilityLiveRegion.Off || !Enum.IsDefined(priority))
            throw new ArgumentOutOfRangeException(nameof(priority));
        // A transport callback may enqueue more requests while Flush is delivering
        // the written prefix. Keep that prefix aligned when dropping its oldest item.
        if (_announcements.Count >= 32)
        {
            _announcements.RemoveAt(0);
            if (_writtenAnnouncements > 0)
                _writtenAnnouncements--;
        }
        _announcements.Add((message, priority == AccessibilityLiveRegion.Assertive));
        ScheduleRender();
    }

    /// <summary>
    /// Move the screen-reader cursor to the node tagged with <paramref name="target"/>.
    /// The target must be mounted by the next commit; otherwise the request is dropped.
    /// </summary>
    public void MoveAccessibilityFocus(AccessibilityFocusTarget target)
    {
        VerifyThread();
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(target);
        int previous = _focusRequests.IndexOf(target);
        if (previous >= 0)
        {
            _focusRequests.RemoveAt(previous);
            if (previous < _writtenFocusRequests)
                _writtenFocusRequests--;
        }
        _focusRequests.Add(target);
        ScheduleRender();
    }

    private void WriteAccessibilityRequests(Snapshot candidate)
    {
        _writtenAnnouncements = _announcements.Count;
        _writtenFocusRequests = _focusRequests.Count;
        foreach (var (message, assertive) in _announcements)
            _buffer.Announce(0, message, assertive);
        if (_focusRequests.Count == 0)
            return;
        var targets = new Dictionary<AccessibilityFocusTarget, uint>(
            ReferenceEqualityComparer.Instance
        );
        foreach (var snapshot in Enumerate(candidate))
            if (snapshot.Node.AccessibilityTarget is { } target)
                targets.TryAdd(target, snapshot.Id);
        foreach (var target in _focusRequests)
            if (targets.TryGetValue(target, out var id))
                _buffer.FocusAccessibility(id);
    }

    private void CommitAccessibility(List<Snapshot> obsolete, List<Snapshot> updates)
    {
        _announcements.RemoveRange(0, _writtenAnnouncements);
        _focusRequests.RemoveRange(0, _writtenFocusRequests);
        _writtenAnnouncements = _writtenFocusRequests = 0;
        foreach (var removed in obsolete)
        foreach (var snapshot in Enumerate(removed))
            _accessibilityHandlers.Remove(snapshot.Id);
        foreach (var snapshot in updates)
            if (snapshot.Node.AccessibilityActions.IsEmpty)
                _accessibilityHandlers.Remove(snapshot.Id);
            else
                _accessibilityHandlers[snapshot.Id] = snapshot.Node;
    }

    private void WriteAccessibilityUpdates(uint id, Node node, Node? old)
    {
        if (
            old is null
                ? !string.IsNullOrEmpty(node.AccessibilityLabel)
                    || node.AccessibilitySemantics != AccessibilitySemantics.Default
                : (old.AccessibilityLabel ?? "") != (node.AccessibilityLabel ?? "")
                    || old.AccessibilitySemantics != node.AccessibilitySemantics
        )
            _buffer.SetAccessibilitySemantics(
                id,
                node.AccessibilityLabel,
                node.AccessibilitySemantics
            );
        var actions = node.AccessibilityActions;
        if (!actions.SameWire(old?.AccessibilityActions ?? AccessibilityActionSet.Empty))
            _buffer.SetAccessibilityActions(
                id,
                actions.StandardFlags,
                actions.Custom.Select(action => action.Name).ToArray()
            );
    }

    private static bool IsAccessibilityEvent(NativeEventKind kind) =>
        kind
            is NativeEventKind.AccessibilityActivate
                or NativeEventKind.AccessibilityIncrement
                or NativeEventKind.AccessibilityDecrement
                or NativeEventKind.AccessibilityCustomAction
                or NativeEventKind.AccessibilityFocusChanged;

    private void DispatchAccessibility(uint id, NativeEventKind kind, float number, string text)
    {
        if (!_accessibilityHandlers.TryGetValue(id, out var node))
        {
            // Native buttons report activation as clicks; tolerate both paths.
            if (kind == NativeEventKind.AccessibilityActivate)
                DispatchClick(id);
            return;
        }
        var actions = node.AccessibilityActions;
        if (kind == NativeEventKind.AccessibilityFocusChanged)
        {
            if (number is 0 or 1)
                actions.OnFocusChanged?.Invoke(number != 0);
            return;
        }
        if (!node.IsEnabled || node.AccessibilitySemantics.IsDisabled)
            return;
        switch (kind)
        {
            case NativeEventKind.AccessibilityActivate:
                if (actions.OnActivate is { } activate)
                    activate();
                else
                    DispatchClick(id);
                break;
            case NativeEventKind.AccessibilityIncrement:
                actions.OnIncrement?.Invoke();
                break;
            case NativeEventKind.AccessibilityDecrement:
                actions.OnDecrement?.Invoke();
                break;
            case NativeEventKind.AccessibilityCustomAction:
                // The index is a hint; the name guards against a list that changed in flight.
                var custom = actions.Custom;
                int index =
                    number >= 0 && number < custom.Length && number == MathF.Truncate(number)
                        ? (int)number
                        : -1;
                if (index < 0 || custom[index].Name != text)
                    index = Array.FindIndex(custom, action => action.Name == text);
                if (index >= 0)
                    custom[index].Handler();
                break;
        }
    }

    private void ClearAccessibility()
    {
        _announcements.Clear();
        _focusRequests.Clear();
        _accessibilityHandlers.Clear();
    }

    private AccessibilityPreferences _accessibility = AccessibilityPreferences.Default;
    private bool _accessibilityDirty;
    private bool ShouldReduceMotion => _reducedMotion || _accessibility.ReduceMotion;

    /// <summary>For native/custom hosts. System reduced motion cannot be disabled by an application override.</summary>
    public void SetSystemAccessibility(AccessibilityPreferences preferences)
    {
        VerifyUsable();
        preferences.Validate();
        if (_accessibility == preferences)
            return;
        var previous = _accessibility;
        _accessibility = preferences;
        if (preferences.ReduceMotion && !previous.ReduceMotion)
            AdvanceTransitions();
        if (preferences.FontScale != previous.FontScale)
        {
            _accessibilityDirty = true;
            ScheduleRender();
        }
    }

    private Node ApplyAccessibility(Node node)
    {
        if (node is not ITextual || !node.AllowsFontScaling || _accessibility.FontScale == 1)
            return node;
        float Scale(float value) =>
            (float)Math.Min(float.MaxValue, (double)value * _accessibility.FontScale);
        node = node with
        {
            Style = node.Style with { FontSize = Scale(node.Style.FontSize) },
            Typography = node.Typography with
            {
                LetterSpacing = (float)
                    Math.Clamp(
                        (double)node.Typography.LetterSpacing * _accessibility.FontScale,
                        -float.MaxValue,
                        float.MaxValue
                    ),
                LineHeight = node.Typography.LineHeight is { } height ? Scale(height) : null,
            },
        };
        if (node is Text text && text.Runs.Length != 0)
            node = text with
            {
                Runs = text
                    .Runs.Select(run =>
                        run.FontSize is { } size ? run with { FontSize = Scale(size) } : run
                    )
                    .ToArray(),
            };
        return node;
    }
}
