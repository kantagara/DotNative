using System.Globalization;
using SkiaSharp;

namespace DotNative.Skia;

// Rich spans use the same line layout for measurement and painting. Spans retain
// their resolved fonts/colors while wrapping and share a baseline on each line.
// Layouts are cached per span array (stable while the node's revision is) and width.
internal sealed class SkiaRichText(SkiaTextCache cache)
{
    private sealed record Piece(SkiaNode Style, SkiaTextFont Font, string Text, float Width);

    private sealed class Line
    {
        internal List<Piece> Pieces { get; } = [];
        internal float Width,
            Ascent,
            Descent,
            Height;
    }

    private readonly BoundedCache<
        (SkiaNode[] Runs, float Width, int Overflow, int MaxLines, float LineHeight),
        List<Line>
    > _layouts = new(1024);

    private List<Line> Layout(SkiaNode node, float width)
    {
        bool wrap = node.TextStyle.Overflow is 0 or 1;
        if (!wrap || !float.IsFinite(width))
            width = float.PositiveInfinity;
        var key = (
            node.Runs,
            width,
            node.TextStyle.Overflow,
            node.TextStyle.MaxLines,
            node.TextStyle.LineHeight
        );
        if (_layouts.TryGet(key, out var cached))
            return cached;
        var lines = new List<Line> { new() };
        foreach (var run in node.Runs)
        {
            var font = cache.Font(run);
            foreach (var value in Tokens(run.Text.Replace("\r\n", "\n").Replace('\r', '\n')))
            {
                if (value == "\n")
                {
                    NewLine();
                    continue;
                }
                float measured = font.Width(value);
                if (wrap && lines[^1].Width > 0 && lines[^1].Width + measured > width)
                {
                    NewLine();
                    if (string.IsNullOrWhiteSpace(value))
                        continue;
                }
                if (wrap && measured > width)
                {
                    string part = "";
                    var elements = StringInfo.GetTextElementEnumerator(value);
                    while (elements.MoveNext())
                    {
                        string next = elements.GetTextElement();
                        if (part.Length > 0 && font.Width(part + next) > width)
                        {
                            Add(part, font.Width(part));
                            NewLine();
                            part = "";
                        }
                        part += next;
                    }
                    Add(part, font.Width(part));
                }
                else
                    Add(value, measured);
            }

            void NewLine()
            {
                Metrics(lines[^1]);
                lines.Add(new());
                Metrics(lines[^1]);
            }
            void Metrics(Line line)
            {
                line.Ascent = Math.Max(line.Ascent, -font.Metrics.Ascent);
                line.Descent = Math.Max(line.Descent, font.Metrics.Descent);
                line.Height = Math.Max(
                    line.Height,
                    node.TextStyle.LineHeight > 0
                        ? node.TextStyle.LineHeight
                        : line.Ascent + line.Descent + font.Metrics.Leading
                );
            }
            void Add(string value, float measured)
            {
                var line = lines[^1];
                line.Pieces.Add(new(run, font, value, measured));
                line.Width += measured;
                Metrics(line);
            }
        }
        if (node.TextStyle.MaxLines > 0 && lines.Count > node.TextStyle.MaxLines)
            lines.RemoveRange(node.TextStyle.MaxLines, lines.Count - node.TextStyle.MaxLines);
        _layouts.Add(key, lines);
        return lines;
    }

    /// <summary>Tokens of regex <c>\n|[^\S\n]+|[^\s]+</c>.</summary>
    internal static IEnumerable<string> Tokens(string text)
    {
        static int Class(char c) =>
            c == '\n' ? 0
            : char.IsWhiteSpace(c) ? 1
            : 2;
        int start = 0;
        for (int i = 1; i <= text.Length; i++)
        {
            if (i == text.Length || text[i - 1] == '\n' || Class(text[i]) != Class(text[i - 1]))
            {
                yield return text[start..i];
                start = i;
            }
        }
    }

    internal SKSize Measure(SkiaNode node, float width)
    {
        var lines = Layout(node, width);
        return new(lines.Max(l => l.Width), lines.Sum(l => l.Height));
    }

    internal (float Width, float Height) Extent(SkiaNode node)
    {
        var size = Measure(
            node,
            Math.Max(0, node.Bounds.Width - node.PaddingLeft - node.PaddingRight)
        );
        return (size.Width, size.Height);
    }

    internal void Draw(SKCanvas canvas, SkiaNode node, SKPaint paint)
    {
        float width = Math.Max(0, node.Bounds.Width - node.PaddingLeft - node.PaddingRight);
        float y = node.Bounds.Top + node.PaddingTop;
        foreach (var line in Layout(node, width))
        {
            float x =
                node.Bounds.Left
                + node.PaddingLeft
                + (
                    node.TextStyle.Alignment switch
                    {
                        1 => (width - line.Width) / 2,
                        2 => width - line.Width,
                        _ => 0,
                    }
                );
            // RTL paragraphs place spans right-to-left; each span is reordered internally.
            IEnumerable<Piece> pieces = node.RightToLeft
                ? Enumerable.Reverse(line.Pieces)
                : line.Pieces;
            foreach (var piece in pieces)
            {
                paint.Color = piece.Style.Foreground;
                SkiaTextCache.Draw(
                    canvas,
                    cache.Shape(piece.Font, piece.Text, node.RightToLeft),
                    x,
                    y + line.Ascent,
                    paint
                );
                Decorate(canvas, piece.Style, piece.Font, paint, x, y + line.Ascent, piece.Width);
                x += piece.Width;
            }
            y += line.Height;
        }
    }

    internal void Prune(bool all = false)
    {
        if (all)
            _layouts.Clear();
        else
            _layouts.RemoveWhere(key => key.Runs.Any(r => r.TextStyle.Typeface.Handle == 0));
    }

    internal static void Decorate(
        SKCanvas canvas,
        SkiaNode node,
        SkiaTextFont font,
        SKPaint paint,
        float x,
        float baseline,
        float width
    )
    {
        if ((node.Decoration & 3) == 0)
            return;
        paint.StrokeWidth = Math.Max(1, node.FontSize / 16);
        if ((node.Decoration & 1) != 0)
            canvas.DrawLine(
                x,
                baseline + (font.Metrics.UnderlinePosition ?? node.FontSize / 8),
                x + width,
                baseline + (font.Metrics.UnderlinePosition ?? node.FontSize / 8),
                paint
            );
        if ((node.Decoration & 2) != 0)
            canvas.DrawLine(
                x,
                baseline + (font.Metrics.StrikeoutPosition ?? -node.FontSize / 3),
                x + width,
                baseline + (font.Metrics.StrikeoutPosition ?? -node.FontSize / 3),
                paint
            );
    }
}
