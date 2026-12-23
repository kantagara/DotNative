using System.Globalization;

namespace DotNative;

/// <summary>
/// Reads the position a native scroll view reports: "revision:viewport", followed by
/// ":jump:shift:following" for a virtual list.
/// </summary>
internal static class ScrollReport
{
    public static bool Decode(
        float offset,
        string text,
        out uint revision,
        out ScrollMetrics metrics,
        out ScrollAnchorReport? anchor
    )
    {
        anchor = null;
        var fields = text.Split(':');
        if (fields.Length != 5)
            return Decode(offset, text, out revision, out metrics);
        anchor = DecodeAnchor(fields[2], fields[3], fields[4]);
        if (anchor is not null)
            return Decode(offset, $"{fields[0]}:{fields[1]}", out revision, out metrics);
        revision = 0;
        metrics = default;
        return false;
    }

    public static bool Decode(
        float offset,
        string text,
        out uint revision,
        out ScrollMetrics metrics
    )
    {
        var split = text.IndexOf(':');
        revision = 0;
        metrics = default;
        if (!float.IsFinite(offset) || offset < 0 || split < 1)
            return false;
        if (
            !TryRevision(text.AsSpan(0, split), out revision)
            || !TryLength(text.AsSpan(split + 1), out var viewport)
            || viewport < 0
        )
            return false;
        metrics = new(offset, viewport);
        return true;
    }

    private static ScrollAnchorReport? DecodeAnchor(string jump, string shift, string following) =>
        TryRevision(jump, out var target)
        && TryLength(shift, out var distance)
        && following is ("0" or "1")
            ? new(target, distance, following == "1")
            : null;

    private static bool TryRevision(ReadOnlySpan<char> text, out uint value) =>
        uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    private static bool TryLength(ReadOnlySpan<char> text, out float value) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
        && float.IsFinite(value);
}
