using System.Runtime.InteropServices;
using System.Text;
using HarfBuzzSharp;
using SkiaSharp;
using SkiaSharp.HarfBuzz;

namespace DotNative.Skia;

// Unicode BiDi (UAX #9, via the native unicode-bidi crate) for one line at a time.
// Pure left-to-right text in a left-to-right paragraph keeps the original single
// shaping call so existing LTR output stays pixel-identical.
internal static unsafe class SkiaBidi
{
    internal readonly record struct Run(int Start, int Length, int Level)
    {
        internal bool RightToLeft => (Level & 1) != 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRun
    {
        internal uint Start,
            End,
            Level;
    }

    [DllImport(
        "dotnative_skia_layout",
        EntryPoint = "dotnative_skia_bidi_runs",
        CallingConvention = CallingConvention.Cdecl
    )]
    private static extern nint NativeRuns(
        byte* text,
        nuint length,
        int baseDirection,
        NativeRun* runs,
        nuint capacity
    );

    /// <summary>True when the line needs BiDi reordering or explicit-direction shaping.</summary>
    internal static bool Needed(string text, bool rightToLeft) =>
        rightToLeft || ContainsRightToLeft(text);

    internal static bool ContainsRightToLeft(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            int c = text[i];
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length)
                c = char.ConvertToUtf32(text[i], text[++i]);
            if (
                c
                is >= 0x0590
                    and <= 0x08FF
                    or >= 0xFB1D
                    and <= 0xFDFF
                    or >= 0xFE70
                    and <= 0xFEFF
                    or >= 0x10800
                    and <= 0x10FFF
                    or >= 0x1E800
                    and <= 0x1EFFF
                    or 0x200F
                    or 0x202B
                    or 0x202E
                    or 0x2067
            )
                return true;
        }
        return false;
    }

    /// <summary>Visual-order runs (leftmost first) with UTF-16 offsets. Base: 0 auto, 1 LTR, 2 RTL.</summary>
    internal static Run[] Runs(string line, int baseDirection)
    {
        if (line.Length == 0)
            return [];
        var utf8 = Encoding.UTF8.GetBytes(line);
        var buffer = new NativeRun[8];
        nint count;
        while (true)
        {
            fixed (byte* text = utf8)
            fixed (NativeRun* runs = buffer)
                count = NativeRuns(
                    text,
                    (nuint)utf8.Length,
                    baseDirection,
                    runs,
                    (nuint)buffer.Length
                );
            if (count < 0)
                throw new InvalidOperationException("BiDi analysis failed.");
            if (count <= buffer.Length)
                break;
            buffer = new NativeRun[count];
        }
        // Map UTF-8 byte offsets back to UTF-16 indices.
        var offsets = new int[utf8.Length + 1];
        int utf16 = 0;
        for (int b = 0; b < utf8.Length; )
        {
            int width = Utf8Width(utf8[b]);
            for (int k = 0; k < width && b + k < utf8.Length; k++)
                offsets[b + k] = utf16;
            b += width;
            utf16 += width == 4 ? 2 : 1;
        }
        offsets[utf8.Length] = utf16;
        var result = new Run[count];
        for (int i = 0; i < count; i++)
        {
            int start = offsets[buffer[i].Start];
            result[i] = new(start, offsets[buffer[i].End] - start, (int)buffer[i].Level);
        }
        return result;
    }

    private static int Utf8Width(byte lead) =>
        lead < 0x80 ? 1
        : lead >= 0xF0 ? 4
        : lead >= 0xE0 ? 3
        : 2;

    /// <summary>One positioned blob for a BiDi line: runs placed left to right in visual order.</summary>
    internal static (float Width, SKTextBlob? Blob) Blob(
        SKShaper shaper,
        SKFont font,
        string line,
        bool rightToLeft
    )
    {
        using var builder = new SKTextBlobBuilder();
        float x = 0;
        bool any = false;
        foreach (var run in Runs(line, rightToLeft ? 2 : 1))
        {
            var shaped = Shape(
                shaper,
                font,
                line.Substring(run.Start, run.Length),
                run.RightToLeft
            );
            if (shaped.Codepoints.Length > 0)
            {
                var positioned = builder.AllocatePositionedRun(font, shaped.Codepoints.Length);
                var glyphs = positioned.Glyphs;
                var positions = positioned.Positions;
                for (int i = 0; i < shaped.Codepoints.Length; i++)
                {
                    glyphs[i] = (ushort)shaped.Codepoints[i];
                    positions[i] = new SKPoint(shaped.Points[i].X + x, shaped.Points[i].Y);
                }
                any = true;
            }
            x += shaped.Width;
        }
        return (x, any ? builder.Build() : null);
    }

    private static SKShaper.Result Shape(
        SKShaper shaper,
        SKFont font,
        string text,
        bool rightToLeft
    )
    {
        using var buffer = new HarfBuzzSharp.Buffer();
        buffer.AddUtf16(text);
        buffer.Direction = rightToLeft ? Direction.RightToLeft : Direction.LeftToRight;
        buffer.GuessSegmentProperties();
        return shaper.Shape(buffer, font);
    }
}
