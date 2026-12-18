using System.Globalization;
using SkiaSharp;

namespace DotNative.Skia;

internal sealed record SkiaTextStyle(
    SKTypeface Typeface,
    int Alignment,
    int MaxLines,
    int Overflow,
    float LineHeight,
    int Weight,
    bool Italic
);

// Measurement and paint share shaping, grapheme-safe wrapping and font metrics.
// Paragraph layouts are cached by (text, font, width, style), so an unchanged
// paragraph is wrapped and shaped once, not on every measure and frame.
internal sealed class SkiaTextRenderer : IDisposable
{
    private sealed record Paragraph(string[] Lines, float[] Widths);

    private readonly record struct ParagraphKey(
        string Text,
        SkiaTextFont Font,
        bool Wrap,
        int Overflow,
        int MaxLines,
        float Width,
        bool RightToLeft
    );

    private readonly BoundedCache<ParagraphKey, Paragraph> _paragraphs = new(2048);

    internal SkiaTextRenderer()
    {
        RichText = new SkiaRichText(Cache);
    }

    internal SkiaTextCache Cache { get; } = new();
    internal SkiaRichText RichText { get; }

    internal SKSize Measure(SkiaNode node, float width)
    {
        if (node.Multiline)
        {
            using var input = new SkiaInputLayout(
                Cache,
                node with
                {
                    Bounds = SKRect.Create(
                        0,
                        0,
                        float.IsFinite(width) ? Math.Max(0, width) : float.PositiveInfinity,
                        0
                    ),
                    PaddingLeft = 0,
                    PaddingRight = 0,
                },
                null
            );
            return new(input.Lines.Max(l => l.Width), input.Lines.Count * input.LineHeight);
        }
        if (node.Runs.Length > 0)
            return RichText.Measure(node, width);
        var font = Cache.Font(node);
        var paragraph = Layout(node, width, font);
        return new SKSize(
            paragraph.Widths.Length == 0 ? 0 : paragraph.Widths.Max(),
            paragraph.Lines.Length * LineHeight(node, font)
        );
    }

    private static float LineHeight(SkiaNode node, SkiaTextFont font) =>
        node.TextStyle.LineHeight > 0
            ? node.TextStyle.LineHeight
            : font.Metrics.Descent - font.Metrics.Ascent + font.Metrics.Leading;

    /// <summary>Area a non-input text node may paint, including lines past its bounds.</summary>
    internal SKRect Reach(SkiaNode node)
    {
        var bounds = node.Bounds;
        float width = 0,
            height = 0;
        if (node.Runs.Length > 0)
            (width, height) = RichText.Extent(node);
        else if (node.Text.Length > 0)
        {
            var font = Cache.Font(node);
            var paragraph = Layout(
                node,
                Math.Max(0, bounds.Width - node.PaddingLeft - node.PaddingRight),
                font
            );
            width = paragraph.Widths.Length == 0 ? 0 : paragraph.Widths.Max();
            height = paragraph.Lines.Length * LineHeight(node, font);
        }
        float margin = node.FontSize;
        return new SKRect(
            Math.Min(bounds.Left, bounds.Left - width) - margin,
            Math.Min(bounds.Top, bounds.MidY - height / 2) - margin,
            Math.Max(bounds.Right, bounds.Left + node.PaddingLeft + width) + margin,
            Math.Max(
                bounds.Bottom,
                Math.Max(bounds.Top + node.PaddingTop + height, bounds.MidY + height / 2)
            ) + margin
        );
    }

    private Paragraph Layout(SkiaNode node, float width, SkiaTextFont font)
    {
        bool wrap = node.Kind is not (3 or 5) && node.TextStyle.Overflow is 0 or 1;
        // Width only affects wrapping and ellipsis; normalize it otherwise so
        // measurement at different available widths shares one entry.
        if (!float.IsFinite(width) || (!wrap && node.TextStyle.Overflow != 5))
            width = float.PositiveInfinity;
        var key = new ParagraphKey(
            node.Text,
            font,
            wrap,
            node.TextStyle.Overflow,
            node.TextStyle.MaxLines,
            width,
            node.RightToLeft
        );
        if (_paragraphs.TryGet(key, out var paragraph))
            return paragraph;
        var lines = Lines(node.Text, wrap, node.TextStyle, width, font);
        paragraph = new(
            [.. lines],
            [.. lines.Select(l => Cache.Shape(font, l, node.RightToLeft).Width)]
        );
        _paragraphs.Add(key, paragraph);
        return paragraph;
    }

    private static List<string> Lines(
        string text,
        bool wrap,
        SkiaTextStyle style,
        float width,
        SkiaTextFont font
    )
    {
        var lines = new List<string>();
        foreach (var paragraph in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            if (!wrap || !float.IsFinite(width))
            {
                lines.Add(paragraph);
                continue;
            }
            string current = "";
            foreach (var token in Tokens(paragraph))
            {
                if (current.Length > 0)
                {
                    if (font.Width(current + token) > width)
                    {
                        lines.Add(current.TrimEnd());
                        current = "";
                    }
                    else
                    {
                        // The whole token fits after the current text, so every
                        // grapheme prefix does too: append without re-shaping each.
                        current += token;
                        continue;
                    }
                }
                if (string.IsNullOrWhiteSpace(token))
                    continue;
                if (font.Width(token) <= width)
                {
                    current = token;
                    continue;
                }
                var elements = StringInfo.GetTextElementEnumerator(token);
                while (elements.MoveNext())
                {
                    string element = elements.GetTextElement();
                    if (current.Length > 0 && font.Width(current + element) > width)
                    {
                        lines.Add(current);
                        current = "";
                    }
                    current += element;
                }
            }
            lines.Add(current);
        }
        int limit = style.MaxLines > 0 ? style.MaxLines : int.MaxValue;
        bool truncated = lines.Count > limit;
        if (truncated)
            lines.RemoveRange(limit, lines.Count - limit);
        if (style.Overflow == 5 && lines.Count > 0 && float.IsFinite(width))
        {
            for (int i = 0; i < lines.Count; i++)
            {
                if (!(truncated && i == lines.Count - 1) && font.Width(lines[i]) <= width)
                    continue;
                string line = lines[i];
                while (line.Length > 0 && font.Width(line + "…") > width)
                {
                    var starts = StringInfo.ParseCombiningCharacters(line);
                    line = line[..starts[^1]];
                }
                lines[i] = font.Width("…") <= width ? line + "…" : "";
            }
        }
        return lines;
    }

    /// <summary>Alternating runs of whitespace and non-whitespace (regex <c>\s+|\S+</c>).</summary>
    internal static IEnumerable<string> Tokens(string text)
    {
        int start = 0;
        for (int i = 1; i <= text.Length; i++)
        {
            if (i == text.Length || char.IsWhiteSpace(text[i]) != char.IsWhiteSpace(text[i - 1]))
            {
                yield return text[start..i];
                start = i;
            }
        }
    }

    internal void Draw(SKCanvas canvas, SkiaNode node, SKPaint paint)
    {
        if (node.Runs.Length > 0)
        {
            RichText.Draw(canvas, node, paint);
            return;
        }
        var font = Cache.Font(node);
        var width = Math.Max(0, node.Bounds.Width - node.PaddingLeft - node.PaddingRight);
        var paragraph = Layout(node, width, font);
        var height = LineHeight(node, font);
        float y = node.Bounds.Top + node.PaddingTop - font.Metrics.Ascent;
        if (node.Kind is 3 or 5)
            y = node.Bounds.MidY - paragraph.Lines.Length * height / 2 - font.Metrics.Ascent;
        for (int i = 0; i < paragraph.Lines.Length; i++)
        {
            float measured = paragraph.Widths[i];
            float x = node.Bounds.Left + node.PaddingLeft;
            int alignment = node.TextStyle.Alignment;
            if (alignment == 1)
                x += (width - measured) / 2;
            else if (alignment == 2)
                x += width - measured;
            SkiaTextCache.Draw(
                canvas,
                Cache.Shape(font, paragraph.Lines[i], node.RightToLeft),
                x,
                y,
                paint
            );
            SkiaRichText.Decorate(canvas, node, font, paint, x, y, measured);
            y += height;
        }
    }

    internal void DrawInput(
        SKCanvas canvas,
        SkiaNode node,
        SKPaint paint,
        SkiaEditingState? editing
    )
    {
        using var layout = new SkiaInputLayout(Cache, node, editing);
        if (node.Multiline)
        {
            layout.DrawMultiline(canvas, node, paint, editing);
            return;
        }
        var font = layout.Font;
        var value = layout.Value;
        float left = layout.Left,
            width = layout.Width,
            caret = layout.Caret,
            offset = layout.Offset,
            baseline = layout.Baseline;
        int save = canvas.Save();
        try
        {
            canvas.ClipRect(SKRect.Create(left, node.Bounds.Top, width, node.Bounds.Height));
            if (editing is { Length: > 0 })
            {
                using var selection = new SKPaint { Color = new SKColor(60, 94, 245, 70) };
                canvas.DrawRect(
                    SKRect.Create(
                        left + caret - offset,
                        baseline + font.Metrics.Ascent,
                        layout.Advance(editing.Start + editing.Length) - caret,
                        font.Metrics.Descent - font.Metrics.Ascent
                    ),
                    selection
                );
            }
            if (value.Length == 0)
                paint.Color = node.PlaceholderColor;
            SkiaTextCache.Draw(
                canvas,
                Cache.Shape(
                    layout.TextFont,
                    value.Length == 0 ? node.Placeholder : layout.Display(value)
                ),
                left - offset,
                baseline,
                paint
            );
            if (editing is not null)
            {
                using var indicator = new SKPaint { Color = node.Foreground, StrokeWidth = 1 };
                canvas.DrawLine(
                    left + caret - offset,
                    baseline + font.Metrics.Ascent,
                    left + caret - offset,
                    baseline + font.Metrics.Descent,
                    indicator
                );
                if (editing.Composing)
                    canvas.DrawLine(
                        left - offset,
                        baseline + 2,
                        left + layout.Advance(value.Length) - offset,
                        baseline + 2,
                        indicator
                    );
            }
        }
        finally
        {
            canvas.RestoreToCount(save);
        }
    }

    /// <summary>Releases cached layouts that reference evicted typefaces.</summary>
    internal void Prune()
    {
        if (!Cache.Prune())
            return;
        _paragraphs.RemoveWhere(key => key.Font.Typeface.Handle == 0);
        RichText.Prune();
    }

    public void Dispose()
    {
        _paragraphs.Clear();
        RichText.Prune(all: true);
        Cache.Dispose();
    }
}
