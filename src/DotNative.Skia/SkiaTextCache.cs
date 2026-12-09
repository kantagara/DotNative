using SkiaSharp;
using SkiaSharp.HarfBuzz;

namespace DotNative.Skia;

/// <summary>
/// Two-generation cache. A hit moves the entry to the current generation; when the
/// current generation fills, the previous one is released. Entries therefore live
/// until the cache has filled twice without using them. Owner thread only.
/// </summary>
internal sealed class BoundedCache<TKey, TValue>(int capacity)
    where TKey : notnull
{
    private Dictionary<TKey, TValue> _current = [],
        _previous = [];

    internal int Count => _current.Count + _previous.Count;

    internal bool TryGet(TKey key, out TValue value)
    {
        if (_current.TryGetValue(key, out value!))
            return true;
        if (!_previous.Remove(key, out value!))
            return false;
        Add(key, value);
        return true;
    }

    internal void Add(TKey key, TValue value)
    {
        if (_current.Count >= capacity)
        {
            Release(_previous.Values);
            _previous = _current;
            _current = [];
        }
        _current[key] = value;
    }

    internal void RemoveWhere(Func<TKey, bool> stale)
    {
        foreach (var map in (Dictionary<TKey, TValue>[])[_current, _previous])
        foreach (var key in map.Keys.Where(stale).ToArray())
        {
            map.Remove(key, out var value);
            (value as IDisposable)?.Dispose();
        }
    }

    internal void Clear()
    {
        Release(_current.Values);
        Release(_previous.Values);
        _current.Clear();
        _previous.Clear();
    }

    private static void Release(IEnumerable<TValue> values)
    {
        foreach (var value in values)
            (value as IDisposable)?.Dispose();
    }
}

/// <summary>A cached font with its typeface and HarfBuzz shaper. Never dispose.</summary>
internal sealed class SkiaTextFont(SKTypeface typeface, SKFont font, SKShaper shaper)
{
    internal SKTypeface Typeface { get; } = typeface;
    internal SKFont Font { get; } = font;
    internal SKShaper Shaper { get; } = shaper;
    internal SKFontMetrics Metrics { get; } = font.Metrics;

    internal float Width(string text) => text.Length == 0 ? 0 : Shaper.Shape(text, Font).Width;
}

/// <summary>Shaped glyph run, reusable across frames.</summary>
internal sealed class SkiaShapedText(float width, SKTextBlob? blob) : IDisposable
{
    internal float Width { get; } = width;
    internal SKTextBlob? Blob { get; } = blob;

    public void Dispose() => Blob?.Dispose();
}

/// <summary>
/// Session text caches: one SKFont per (typeface, size, synthesis), one SKShaper per
/// typeface and shaped glyph runs per (font, string). Typefaces are owned by
/// <see cref="SkiaResources"/>; <see cref="Prune"/> drops entries for evicted ones.
/// </summary>
internal sealed class SkiaTextCache : IDisposable
{
    private const int MaxShaped = 4096;
    private readonly Dictionary<(SKTypeface, float, bool, float), SkiaTextFont> _fonts = [];
    private readonly Dictionary<SKTypeface, SKShaper> _shapers = new(
        ReferenceEqualityComparer.Instance
    );
    private readonly Dictionary<SKTypeface, (int Weight, bool Italic)> _styles = new(
        ReferenceEqualityComparer.Instance
    );
    private readonly BoundedCache<
        (SkiaTextFont Font, string Text, bool RightToLeft),
        SkiaShapedText
    > _shaped = new(MaxShaped);

    internal SkiaTextFont Font(SkiaNode node)
    {
        var typeface = node.TextStyle.Typeface;
        if (!_styles.TryGetValue(typeface, out var style))
        {
            using var fontStyle = typeface.FontStyle;
            style = (fontStyle.Weight, typeface.IsItalic);
            _styles.Add(typeface, style);
        }
        bool embolden = node.TextStyle.Weight >= 600 && style.Weight < 600;
        float skew = node.TextStyle.Italic && !style.Italic ? -.2f : 0;
        var key = (typeface, node.FontSize, embolden, skew);
        if (_fonts.TryGetValue(key, out var cached))
            return cached;
        if (!_shapers.TryGetValue(typeface, out var shaper))
        {
            shaper = new SKShaper(typeface);
            _shapers.Add(typeface, shaper);
        }
        var font = new SKFont(typeface, node.FontSize) { Embolden = embolden, SkewX = skew };
        cached = new SkiaTextFont(typeface, font, shaper);
        _fonts.Add(key, cached);
        return cached;
    }

    /// <summary>Shaped glyphs for a final line. Use the result before the next call.</summary>
    /// <remarks>
    /// Text containing right-to-left characters, or any text in a right-to-left
    /// paragraph, is split into Unicode BiDi runs in visual order and each run is
    /// shaped with its explicit direction. Pure LTR text keeps the single-run path.
    /// </remarks>
    internal SkiaShapedText Shape(SkiaTextFont font, string text, bool rightToLeft = false)
    {
        rightToLeft &= text.Length > 0;
        if (_shaped.TryGet((font, text, rightToLeft), out var shaped))
            return shaped;
        SKTextBlob? blob = null;
        float width = 0;
        if (text.Length > 0 && SkiaBidi.Needed(text, rightToLeft))
            (width, blob) = SkiaBidi.Blob(font.Shaper, font.Font, text, rightToLeft);
        else if (text.Length > 0)
        {
            // Same glyphs and positions DrawShapedText produces, built once.
            var result = font.Shaper.Shape(text, font.Font);
            width = result.Width;
            if (result.Codepoints.Length > 0)
            {
                using var builder = new SKTextBlobBuilder();
                var run = builder.AllocatePositionedRun(font.Font, result.Codepoints.Length);
                var glyphs = run.Glyphs;
                var positions = run.Positions;
                for (int i = 0; i < result.Codepoints.Length; i++)
                {
                    glyphs[i] = (ushort)result.Codepoints[i];
                    positions[i] = result.Points[i];
                }
                blob = builder.Build();
            }
        }
        shaped = new SkiaShapedText(width, blob);
        _shaped.Add((font, text, rightToLeft), shaped);
        return shaped;
    }

    internal static void Draw(
        SKCanvas canvas,
        SkiaShapedText shaped,
        float x,
        float y,
        SKPaint paint
    )
    {
        if (shaped.Blob is { } blob)
            canvas.DrawText(blob, x, y, paint);
    }

    /// <summary>Drops cached fonts, shapers and runs whose typeface was evicted.</summary>
    internal bool Prune()
    {
        var dead = new HashSet<SKTypeface>(
            _shapers.Keys.Where(t => t.Handle == 0),
            ReferenceEqualityComparer.Instance
        );
        if (dead.Count == 0)
            return false;
        _shaped.RemoveWhere(key => dead.Contains(key.Font.Typeface));
        foreach (var key in _fonts.Keys.Where(k => dead.Contains(k.Item1)).ToArray())
        {
            _fonts.Remove(key, out var font);
            font!.Font.Dispose();
        }
        foreach (var typeface in dead)
        {
            _shapers.Remove(typeface, out var shaper);
            shaper!.Dispose();
            _styles.Remove(typeface);
        }
        return true;
    }

    public void Dispose()
    {
        _shaped.Clear();
        foreach (var font in _fonts.Values)
            font.Font.Dispose();
        foreach (var shaper in _shapers.Values)
            shaper.Dispose();
        _fonts.Clear();
        _shapers.Clear();
        _styles.Clear();
    }
}
