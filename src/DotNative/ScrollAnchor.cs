namespace DotNative;

/// <summary>
/// How a native virtual list holds its position when rows change. A new <c>Jump</c> goes to the
/// requested offset. Otherwise the first visible row stays in place, or the end stays visible when
/// the list was within <c>Tolerance</c> of it (negative: never). <c>End</c> marks a jump to the end,
/// whose offset is only an estimate until the last rows are measured.
/// </summary>
internal readonly record struct ScrollAnchor(uint Jump, float Shift, float Tolerance, bool End);

internal readonly record struct ScrollAnchorReport(uint Jump, float Shift, bool Following);
