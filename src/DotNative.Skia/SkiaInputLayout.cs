using System.Globalization;
using SkiaSharp;
using SkiaSharp.HarfBuzz;

namespace DotNative.Skia;

// Shared geometry for field drawing, caret placement and pointer-to-text mapping.
internal sealed class SkiaInputLayout : IDisposable
{
    private readonly bool password;
    private readonly bool multiline;

    internal sealed record Line(int Start, int End, float Width);

    internal List<Line> Lines { get; } = [];
    internal float LineHeight { get; }
    private readonly float top,
        verticalOffset;
    private readonly int caretIndex;

    internal SkiaTextFont TextFont { get; }
    internal SKFont Font => TextFont.Font;
    internal SKShaper Shaper => TextFont.Shaper;
    internal string Value { get; }
    internal float Left { get; }
    internal float Width { get; }
    internal float Caret { get; }
    internal float Offset { get; }
    internal float Baseline { get; }

    internal SkiaInputLayout(SkiaTextCache cache, SkiaNode node, SkiaEditingState? editing)
    {
        password = node.Password;
        multiline = node.Multiline;
        TextFont = cache.Font(node);
        Value = editing?.Text ?? node.Text;
        Left = node.Bounds.Left + node.PaddingLeft;
        Width = Math.Max(0, node.Bounds.Width - node.PaddingLeft - node.PaddingRight);
        Caret = Advance(editing?.Start ?? 0);
        Offset = editing is null ? 0 : Math.Max(0, Caret - Width + 2);
        Baseline = node.Bounds.MidY - (TextFont.Metrics.Ascent + TextFont.Metrics.Descent) / 2;
        LineHeight =
            node.TextStyle.LineHeight > 0
                ? node.TextStyle.LineHeight
                : TextFont.Metrics.Descent - TextFont.Metrics.Ascent + TextFont.Metrics.Leading;
        top = node.Bounds.Top + node.PaddingTop;
        caretIndex = editing?.Start ?? 0;
        if (multiline)
        {
            BuildLines();
            int row = RowAt(caretIndex);
            verticalOffset = editing is null
                ? 0
                : Math.Max(0, (row + 1) * LineHeight - Math.Max(0, node.Bounds.Bottom - top));
        }
    }

    internal string Display(string value) =>
        password ? new string('•', StringInfo.ParseCombiningCharacters(value).Length) : value;

    internal float Advance(int end) =>
        Shaper.Shape(Display(Value[..Math.Clamp(end, 0, Value.Length)]), Font).Width;

    internal int HitTest(SKPoint point)
    {
        if (multiline)
        {
            int row = Math.Clamp(
                (int)Math.Floor((point.Y - top + verticalOffset) / LineHeight),
                0,
                Lines.Count - 1
            );
            var line = Lines[row];
            int closestIndex = line.Start;
            float best = float.PositiveInfinity;
            foreach (
                int index in StringInfo
                    .ParseCombiningCharacters(Value[line.Start..line.End])
                    .Select(i => line.Start + i)
                    .Append(line.End)
            )
            {
                float distanceToPoint = Math.Abs(Measure(line.Start, index) - (point.X - Left));
                if (distanceToPoint < best)
                {
                    best = distanceToPoint;
                    closestIndex = index;
                }
            }
            return closestIndex;
        }
        float x = point.X;
        float desired = x - Left + Offset;
        int closest = 0;
        float distance = Math.Abs(desired);
        foreach (var boundary in StringInfo.ParseCombiningCharacters(Value).Append(Value.Length))
        {
            float candidate = Math.Abs(Advance(boundary) - desired);
            if (candidate < distance)
            {
                closest = boundary;
                distance = candidate;
            }
        }
        return closest;
    }

    internal SKRect CaretBounds =>
        multiline
            ? SKRect.Create(
                Left + Measure(Lines[RowAt(caretIndex)].Start, caretIndex),
                top + RowAt(caretIndex) * LineHeight - verticalOffset,
                1,
                LineHeight
            )
            : SKRect.Create(
                Left + Caret - Offset,
                Baseline + TextFont.Metrics.Ascent,
                1,
                TextFont.Metrics.Descent - TextFont.Metrics.Ascent
            );

    private float Measure(int start, int end) =>
        Shaper.Shape(Display(Value[start..Math.Clamp(end, start, Value.Length)]), Font).Width;

    private int RowAt(int index)
    {
        for (int i = Lines.Count - 1; i >= 0; i--)
            if (index >= Lines[i].Start)
                return i;
        return 0;
    }

    private void BuildLines()
    {
        int start = 0;
        foreach (int index in StringInfo.ParseCombiningCharacters(Value))
        {
            if (Value[index] is '\n' or '\r')
            {
                // CRLF is a single grapheme; consume both without an extra empty line.
                int length =
                    Value[index] == '\r' && index + 1 < Value.Length && Value[index + 1] == '\n'
                        ? 2
                        : 1;
                Lines.Add(new(start, index, Measure(start, index)));
                start = index + length;
                continue;
            }
            int next = index + StringInfo.GetNextTextElementLength(Value, index);
            if (index > start && Measure(start, next) > Width)
            {
                Lines.Add(new(start, index, Measure(start, index)));
                start = index;
            }
        }
        Lines.Add(new(start, Value.Length, Measure(start, Value.Length)));
    }

    internal void DrawMultiline(
        SKCanvas canvas,
        SkiaNode node,
        SKPaint paint,
        SkiaEditingState? editing
    )
    {
        int save = canvas.Save();
        try
        {
            canvas.ClipRect(SKRect.Create(Left, top, Width, Math.Max(0, node.Bounds.Bottom - top)));
            if (Value.Length == 0)
            {
                paint.Color = node.PlaceholderColor;
                canvas.DrawShapedText(
                    Shaper,
                    node.Placeholder,
                    Left,
                    top - TextFont.Metrics.Ascent,
                    SKTextAlign.Left,
                    Font,
                    paint
                );
            }
            for (int row = 0; row < Lines.Count; row++)
            {
                var line = Lines[row];
                float y = top + row * LineHeight - verticalOffset;
                if (y + LineHeight < top || y > node.Bounds.Bottom)
                    continue;
                if (editing is { Length: > 0 })
                {
                    int start = Math.Max(line.Start, editing.Start),
                        end = Math.Min(line.End, editing.Start + editing.Length);
                    if (end > start)
                    {
                        using var selection = new SKPaint { Color = new SKColor(60, 94, 245, 70) };
                        float left = Measure(line.Start, start);
                        canvas.DrawRect(
                            SKRect.Create(
                                Left + left,
                                y,
                                Measure(line.Start, end) - left,
                                LineHeight
                            ),
                            selection
                        );
                    }
                }
                paint.Color = node.Foreground;
                canvas.DrawShapedText(
                    Shaper,
                    Display(Value[line.Start..line.End]),
                    Left,
                    y - TextFont.Metrics.Ascent,
                    SKTextAlign.Left,
                    Font,
                    paint
                );
                if (editing?.Composing == true)
                    canvas.DrawLine(
                        Left,
                        y - TextFont.Metrics.Ascent + 2,
                        Left + line.Width,
                        y - TextFont.Metrics.Ascent + 2,
                        paint
                    );
            }
            if (editing is not null)
            {
                using var caret = new SKPaint { Color = node.Foreground };
                canvas.DrawRect(CaretBounds, caret);
            }
        }
        finally
        {
            canvas.RestoreToCount(save);
        }
    }

    // Font and shaper belong to the session text cache.
    public void Dispose() { }
}
