namespace DotNative;

public readonly record struct ScrollMetrics(float Offset, float ViewportExtent);

/// <summary>One controller per mounted scroll view; offsets use logical pixels.</summary>
public sealed class ScrollController : ReactiveSource
{
    private float _offset,
        _viewport,
        _requestedOffset;
    private uint _revision,
        _jump;

    // A list correction keeps the reading position; it is not a new destination. Native lists
    // hold that position themselves, so reports that cross a correction on the way stay valid.
    private float _shift;
    private bool _pinned,
        _end;
    private bool? _following;
    public float Offset
    {
        get
        {
            TrackRead();
            return _offset;
        }
    }
    public float ViewportExtent
    {
        get
        {
            TrackRead();
            return _viewport;
        }
    }

    public void JumpTo(float offset)
    {
        VerifyCanWrite();
        if (!float.IsFinite(offset) || offset < 0)
            throw new ArgumentOutOfRangeException(nameof(offset));
        _revision = checked(_revision + 1);
        _jump = _revision;
        _shift = 0;
        _pinned = _end = false;
        _following = null;
        _offset = _requestedOffset = offset;
        PublishChange();
    }

    internal void JumpToEnd(float offset)
    {
        JumpTo(offset);
        _pinned = _end = true;
    }

    /// <summary>Distance from the end within which a virtual list follows it; null for an ordinary scroll view.</summary>
    internal float? EndTolerance { get; set; }

    internal void VerifyCanChange() => VerifyCanWrite();

    /// <summary>Whether the native list stays at its end; null until a native list reports it for this position.</summary>
    internal bool? Following => _following;

    /// <summary>
    /// Moves the expected offset after rows changed. <paramref name="shift"/> is how far the first
    /// visible row moved. <paramref name="pinned"/> keeps the end visible without following appends.
    /// </summary>
    internal void Correct(float offset, float shift, bool pinned)
    {
        VerifyCanWrite();
        if (offset == _offset && shift == 0 && pinned == _pinned)
            return;
        _revision = checked(_revision + 1);
        _shift += shift;
        _pinned = pinned;
        _offset = _requestedOffset = offset;
        PublishChange();
    }

    internal (uint Revision, float Offset, ScrollAnchor? Anchor) Request
    {
        get
        {
            TrackRead();
            return (
                _revision,
                _requestedOffset,
                EndTolerance is { } tolerance
                    ? new(
                        _jump,
                        _shift,
                        tolerance >= 0 ? tolerance
                            : _pinned ? 1
                            : -1,
                        _end
                    )
                    : null
            );
        }
    }

    internal bool Report(uint revision, ScrollMetrics metrics)
    {
        VerifyCanWrite();
        if (revision != _revision)
            return false;
        if (_offset == metrics.Offset && _viewport == metrics.ViewportExtent)
            return true;
        _offset = _requestedOffset = metrics.Offset;
        _viewport = metrics.ViewportExtent;
        PublishChange();
        return true;
    }

    /// <summary>Accepts a native list's position unless the application has since asked for another one.</summary>
    internal bool Report(uint revision, ScrollMetrics metrics, ScrollAnchorReport report)
    {
        VerifyCanWrite();
        if (report.Jump != _jump)
            return false;
        _following = report.Following;
        float offset = metrics.Offset;
        if (revision != _revision)
            // Rows changed after this report was sent. A list at its end stays there.
            offset = report.Following
                ? _offset
                : Math.Max(0, metrics.Offset + (_shift - report.Shift));
        if (_offset == offset && _viewport == metrics.ViewportExtent)
            return true;
        _offset = _requestedOffset = offset;
        _viewport = metrics.ViewportExtent;
        PublishChange();
        return true;
    }
}
