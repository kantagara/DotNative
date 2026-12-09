using System.Globalization;
using DotNative;
using SkiaSharp;

namespace DotNative.Skia;

/// <summary>Snapshot for an OS text-input adapter; coordinates are logical viewport coordinates.</summary>
public sealed record SkiaTextInput(
    uint Id,
    string Text,
    bool Password,
    SKRect Bounds,
    SKRect CaretBounds,
    bool Multiline = false
)
{
    public TextInputOptions Input { get; init; } = TextInputOptions.Default;
    public float FontSize { get; init; } = 14;
}

public sealed partial class SkiaRenderer
{
    private uint _focus;
    private SkiaEditingState? _editing;
    private readonly Dictionary<uint, (uint Revision, float Offset)> _scrolls = [];
    private readonly Dictionary<uint, (uint Revision, float Width, float Height)> _reported = [];
    private readonly Dictionary<uint, uint> _focusRevisions = [];
    public long Revision { get; private set; }

    public SkiaTextInput? TextInput
    {
        get
        {
            Verify();
            var entry = _scene.Find(_focus);
            if (entry is not { Enabled: true, Node.Kind: 5 })
                return null;
            using var layout = new SkiaInputLayout(_text.Cache, entry.Node, _editing);
            return new(
                entry.Node.Id,
                entry.Node.Text,
                entry.Node.Password,
                entry.Transform.MapRect(entry.Node.Bounds),
                entry.Transform.MapRect(layout.CaretBounds),
                entry.Node.Multiline
            )
            {
                Input = entry.Node.Input,
                FontSize = entry.Node.FontSize,
            };
        }
    }

    /// <summary>Focus a text field or activate a button after host gesture recognition.</summary>
    public bool Activate(RenderHost host, float x, float y)
    {
        Verify();
        uint target = _scene.HitTest(x, y, 0);
        uint field = _scene.Find(target)?.Node.Kind == 5 ? target : 0;
        SetFocus(host, field);
        return field != 0 || Click(host, x, y);
    }

    public int TextPositionAt(float x, float y)
    {
        Verify();
        var entry = _scene.Find(_focus);
        if (entry is null || !entry.Invertible || !float.IsFinite(x) || !float.IsFinite(y))
            return 0;
        using var layout = new SkiaInputLayout(_text.Cache, entry.Node, _editing);
        return layout.HitTest(entry.Inverse.MapPoint(x, y));
    }

    public void SetFocus(RenderHost host, uint id)
    {
        Verify();
        if (id != 0 && _scene.Find(id) is not { Enabled: true, Node.Kind: 5 })
            throw new ArgumentException("Not an enabled text field.", nameof(id));
        if (id == _focus)
            return;
        var old = _focus;
        _focus = id;
        _editing = null;
        if (old != 0)
            host.DispatchInput(old, NativeEventKind.FocusChanged, 0, "");
        if (id != 0)
            host.DispatchInput(id, NativeEventKind.FocusChanged, 1, "");
        Revision++;
    }

    /// <summary>The host's IME supplies the full committed value, never raw key codes.</summary>
    public void CommitText(RenderHost host, uint id, string value)
    {
        Verify();
        ArgumentNullException.ThrowIfNull(value);
        if (_focus == id && TextInput is not null)
            host.DispatchInput(id, NativeEventKind.TextChanged, 0, value);
    }

    /// <summary>Update selection and in-progress IME text without changing application state.</summary>
    public void UpdateEditing(
        uint id,
        string text,
        int selectionStart,
        int selectionLength,
        bool composing = false
    )
    {
        Verify();
        ArgumentNullException.ThrowIfNull(text);
        if (
            selectionStart < 0
            || selectionLength < 0
            || selectionStart > text.Length - selectionLength
        )
            throw new ArgumentOutOfRangeException(nameof(selectionStart));
        if (_focus != id || TextInput is null)
            return;
        _editing = new(id, text, selectionStart, selectionLength, composing);
        Revision++;
    }

    public void FocusNext(RenderHost host)
    {
        Verify();
        var inputs = _scene.Nodes.ToArray().Where(n => n.Enabled && n.Node.Kind == 5).ToArray();
        if (inputs.Length == 0)
            return;
        int index = Array.FindIndex(inputs, n => n.Node.Id == _focus);
        SetFocus(host, inputs[(index + 1) % inputs.Length].Node.Id);
    }

    public void SubmitText(RenderHost host)
    {
        Verify();
        if (TextInput is { } input)
            host.DispatchInput(
                input.Id,
                NativeEventKind.TextSubmitted,
                0,
                _editing is { Composing: false } editing && editing.Id == input.Id
                    ? editing.Text
                    : input.Text
            );
    }

    public bool ScrollBy(RenderHost host, float x, float y, float delta)
    {
        Verify();
        if (!float.IsFinite(delta))
            return false;
        var id = _scene.HitTest(x, y, 4);
        return ScrollNodeBy(host, id, delta);
    }

    private bool ScrollNodeBy(RenderHost host, uint id, float delta)
    {
        var entry = _scene.Find(id);
        if (entry is null || !entry.Enabled)
            return false;
        var nodes = _scene.Snapshot();
        var node = entry.Node;
        var offset = Math.Clamp(
            node.ScrollOffset + delta,
            0,
            ScrollLimit(node, ScrollExtents(nodes))
        );
        if (offset == node.ScrollOffset)
            return false;
        _scrolls[id] = (node.ScrollRevision, offset);
        _scene = ResolveScrolls(nodes);
        ReportScroll(host, _scene.Find(id)!.Node);
        Revision++;
        return true;
    }

    // Farthest right/bottom edge of each scroll view's direct children, in one pass.
    private static Dictionary<uint, (float Right, float Bottom)> ScrollExtents(SkiaNode[] nodes)
    {
        var scrolls = new Dictionary<uint, (float Right, float Bottom)>();
        foreach (var node in nodes)
            if (node.Kind == 4)
                scrolls.TryAdd(node.Id, (float.NegativeInfinity, float.NegativeInfinity));
        foreach (var node in nodes)
            if (node.Parent != 0 && scrolls.TryGetValue(node.Parent, out var extent))
                scrolls[node.Parent] = (
                    Math.Max(extent.Right, node.Bounds.Right),
                    Math.Max(extent.Bottom, node.Bounds.Bottom)
                );
        return scrolls;
    }

    private static float ScrollLimit(
        SkiaNode scroll,
        Dictionary<uint, (float Right, float Bottom)> extents
    )
    {
        bool horizontal = scroll.ScrollAxis == 1;
        float edge = horizontal ? scroll.Bounds.Right : scroll.Bounds.Bottom;
        var children = extents[scroll.Id];
        float extent = horizontal ? children.Right : children.Bottom;
        return Math.Max(0, (float.IsNegativeInfinity(extent) ? edge : extent) - edge);
    }

    private SkiaScene ResolveScrolls(SkiaNode[] nodes)
    {
        var extents = ScrollExtents(nodes);
        foreach (var stale in _scrolls.Keys.Where(id => !extents.ContainsKey(id)).ToArray())
            _scrolls.Remove(stale);
        for (int i = 0; i < nodes.Length; i++)
        {
            var node = nodes[i];
            if (node.Kind != 4)
                continue;
            var offset =
                _scrolls.TryGetValue(node.Id, out var stored)
                && stored.Revision == node.ScrollRevision
                    ? stored.Offset
                    : node.ScrollOffset;
            offset = Math.Clamp(offset, 0, ScrollLimit(node, extents));
            _scrolls[node.Id] = (node.ScrollRevision, offset);
            nodes[i] = node with { ScrollOffset = offset };
        }
        return SkiaScene.Create(nodes);
    }

    private static void ReportScroll(RenderHost host, SkiaNode node) =>
        host.DispatchInput(
            node.Id,
            NativeEventKind.ScrollChanged,
            node.ScrollOffset,
            FormattableString.Invariant(
                $"{node.ScrollRevision}:{(node.ScrollAxis == 1 ? node.Bounds.Width : node.Bounds.Height)}"
            )
        );

    /// <summary>Call after application dispatcher work, never from Flush.</summary>
    public void DispatchPendingEvents(RenderHost host)
    {
        Verify();
        var nodes = _scene.Snapshot();
        var live = nodes.Select(n => n.Id).ToHashSet();
        foreach (var stale in _reported.Keys.Where(id => !live.Contains(id)).ToArray())
            _reported.Remove(stale);
        foreach (var stale in _focusRevisions.Keys.Where(id => !live.Contains(id)).ToArray())
            _focusRevisions.Remove(stale);
        if (_focus != 0 && TextInput is null)
            SetFocus(host, 0);
        foreach (var node in nodes)
        {
            if (node.LayoutObserver != 0)
            {
                var measure = (node.LayoutObserver, node.Bounds.Width, node.Bounds.Height);
                if (!_reported.TryGetValue(node.Id, out var old) || old != measure)
                {
                    _reported[node.Id] = measure;
                    host.DispatchInput(
                        node.Id,
                        NativeEventKind.LayoutMeasured,
                        node.Bounds.Height,
                        FormattableString.Invariant($"{node.LayoutObserver}:{node.Bounds.Width}")
                    );
                }
            }
            if (
                node.Kind == 5
                && node.FocusRevision != 0
                && _focusRevisions.GetValueOrDefault(node.Id) != node.FocusRevision
            )
            {
                _focusRevisions[node.Id] = node.FocusRevision;
                if (node.FocusRequested && node.Enabled)
                    SetFocus(host, node.Id);
                else if (_focus == node.Id)
                    SetFocus(host, 0);
            }
            if (node.Kind == 4)
                ReportScroll(host, node);
        }
    }
}

internal sealed record SkiaEditingState(
    uint Id,
    string Text,
    int Start,
    int Length,
    bool Composing
);
