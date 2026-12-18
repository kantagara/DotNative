using System.Globalization;
using System.Text;
using DotNative.ContractSample;

/// <summary>Boundary and seeded random values of the reference DTOs, and structural equality for them.</summary>
internal static class Samples
{
    private static readonly string[] Texts =
    [
        "",
        "plain",
        "héllo wörld",
        "emoji \U0001F600\U0001F9EA",
        "\u0000nul",
        "line\nbreak\r\n\ttab",
        "‮RTL‬",
    ];

    private static readonly string[] Links =
    [
        "https://example.com/a?b=c#d",
        "relative/path?x=1",
        "mailto:someone@example.com",
        "file:///tmp/a%20b",
        "",
    ];

    internal static string Text(Random random)
    {
        if (random.Next(3) == 0)
            return Texts[random.Next(Texts.Length)];
        var builder = new StringBuilder();
        for (var i = random.Next(0, 40); i > 0; i--)
        {
            var scalar =
                random.Next(5) == 0
                    ? random.Next(0x10000, 0x10FFFF + 1)
                    : random.Next(0x20, 0xD7FF);
            builder.Append(char.ConvertFromUtf32(scalar));
        }
        return builder.ToString();
    }

    private static byte[] Bytes(Random random)
    {
        var data = new byte[random.Next(4) == 0 ? 0 : random.Next(1, 300)];
        random.NextBytes(data);
        return data;
    }

    private static long Long(Random random) =>
        random.Next(4) switch
        {
            0 => long.MinValue,
            1 => long.MaxValue,
            _ => random.NextInt64(long.MinValue, long.MaxValue),
        };

    private static double Double(Random random) =>
        random.Next(10) switch
        {
            0 => double.NaN,
            1 => double.PositiveInfinity,
            2 => double.NegativeInfinity,
            3 => -0.0,
            4 => double.Epsilon,
            5 => double.MaxValue,
            6 => double.MinValue,
            _ => (random.NextDouble() - 0.5) * Math.Pow(10, random.Next(-30, 30)),
        };

    private static float Float(Random random) =>
        random.Next(8) switch
        {
            0 => float.NaN,
            1 => float.PositiveInfinity,
            2 => float.Epsilon,
            3 => float.MaxValue,
            4 => float.MinValue,
            _ => (float)((random.NextDouble() - 0.5) * Math.Pow(10, random.Next(-30, 30))),
        };

    private static decimal Decimal(Random random) =>
        random.Next(6) switch
        {
            0 => decimal.MaxValue,
            1 => decimal.MinValue,
            2 => 0.0000000000000000000000000001m,
            3 => 1.10m,
            _ => new decimal(
                random.Next(),
                random.Next(),
                random.Next(),
                random.Next(2) == 0,
                (byte)random.Next(0, 29)
            ),
        };

    internal static DateTimeOffset When(Random random)
    {
        switch (random.Next(6))
        {
            case 0:
                return DateTimeOffset.MinValue;
            case 1:
                return DateTimeOffset.MaxValue;
            case 2:
                return DateTimeOffset.UnixEpoch;
            default:
                var utc = new DateTimeOffset(
                    random.Next(1900, 2100),
                    random.Next(1, 13),
                    random.Next(1, 28),
                    random.Next(24),
                    random.Next(60),
                    random.Next(60),
                    TimeSpan.Zero
                ).AddTicks(random.Next(0, 10_000_000));
                var offset = TimeSpan.FromMinutes(random.Next(-14 * 60, 14 * 60 + 1));
                return new DateTimeOffset(utc.UtcDateTime.Ticks + offset.Ticks, offset);
        }
    }

    private static TimeSpan Elapsed(Random random) =>
        random.Next(5) switch
        {
            0 => TimeSpan.MinValue,
            1 => TimeSpan.MaxValue,
            2 => TimeSpan.Zero,
            _ => TimeSpan.FromTicks(Long(random)),
        };

    internal static Scalars Scalars(Random random) =>
        new(
            random.Next(2) == 0,
            random.Next(4) switch
            {
                0 => sbyte.MinValue,
                1 => sbyte.MaxValue,
                _ => (sbyte)random.Next(sbyte.MinValue, sbyte.MaxValue + 1),
            },
            random.Next(4) switch
            {
                0 => short.MinValue,
                1 => short.MaxValue,
                _ => (short)random.Next(short.MinValue, short.MaxValue + 1),
            },
            random.Next(4) switch
            {
                0 => int.MinValue,
                1 => int.MaxValue,
                _ => random.Next(int.MinValue, int.MaxValue),
            },
            Long(random),
            random.Next(4) switch
            {
                0 => byte.MinValue,
                1 => byte.MaxValue,
                _ => (byte)random.Next(256),
            },
            random.Next(4) switch
            {
                0 => ushort.MinValue,
                1 => ushort.MaxValue,
                _ => (ushort)random.Next(65536),
            },
            random.Next(4) switch
            {
                0 => uint.MinValue,
                1 => uint.MaxValue,
                _ => (uint)random.NextInt64(0, uint.MaxValue + 1L),
            },
            random.Next(4) switch
            {
                0 => ulong.MinValue,
                1 => ulong.MaxValue,
                2 => long.MaxValue + 1UL,
                _ => unchecked((ulong)random.NextInt64(long.MinValue, long.MaxValue)),
            },
            Float(random),
            Double(random),
            Decimal(random),
            Text(random),
            Bytes(random),
            Bytes(random),
            When(random),
            Elapsed(random),
            random.Next(5) == 0 ? Guid.Empty : new Guid(Bytes16(random)),
            new Uri(Links[random.Next(Links.Length)], UriKind.RelativeOrAbsolute),
            random.Next(3) == 0 ? (Shade)random.Next(2, 1000) : (Shade)random.Next(2),
            random.Next(3) == 0 ? (Priority)random.Next(1, 256) : Priority.Low
        );

    private static byte[] Bytes16(Random random)
    {
        var data = new byte[16];
        random.NextBytes(data);
        return data;
    }

    private static T? Maybe<T>(Random random, Func<T> make)
        where T : struct => random.Next(3) == 0 ? null : make();

    private static T? MaybeRef<T>(Random random, Func<T> make)
        where T : class => random.Next(3) == 0 ? null : make();

    internal static Point Point(Random random) => new(Double(random), Double(random));

    internal static Nullables Nullables(Random random) =>
        new(
            Maybe(random, () => random.Next(2) == 0),
            Maybe(random, () => random.Next(int.MinValue, int.MaxValue)),
            Maybe(random, () => unchecked((ulong)Long(random))),
            Maybe(random, () => Double(random)),
            Maybe(random, () => Decimal(random)),
            MaybeRef(random, () => Text(random)),
            MaybeRef(random, () => Bytes(random)),
            Maybe(random, () => When(random)),
            Maybe(random, () => Elapsed(random)),
            Maybe(random, () => new Guid(Bytes16(random))),
            MaybeRef(
                random,
                () => new Uri(Links[random.Next(Links.Length)], UriKind.RelativeOrAbsolute)
            ),
            Maybe(random, () => (Shade)random.Next(0, 5)),
            Maybe(random, () => Point(random)),
            MaybeRef(random, () => Scalars(random))
        );

    private static Tree Tree(Random random, int depth) =>
        new(
            Text(random),
            depth == 0
                ? []
                : Enumerable
                    .Range(0, random.Next(0, 4))
                    .Select(_ => Tree(random, depth - 1))
                    .ToList()
        );

    internal static Collections Collections(Random random)
    {
        var counts = new Dictionary<string, long>();
        for (var i = random.Next(0, 8); i > 0; i--)
            counts[Text(random)] = Long(random);
        var labels = new Dictionary<int, string>();
        for (var i = random.Next(0, 8); i > 0; i--)
            labels[random.Next(4) == 0 ? int.MinValue + random.Next(2) : random.Next()] = Text(
                random
            );
        var nested = new Dictionary<string, IReadOnlyList<Point>>();
        for (var i = random.Next(0, 4); i > 0; i--)
            nested[Text(random)] = Enumerable
                .Range(0, random.Next(0, 4))
                .Select(_ => Point(random))
                .ToList();
        return new Collections(
            Enumerable
                .Range(0, random.Next(0, 200))
                .Select(_ => random.Next(int.MinValue, int.MaxValue))
                .ToList(),
            Enumerable.Range(0, random.Next(0, 10)).Select(_ => Text(random)).ToArray(),
            Enumerable.Range(0, random.Next(0, 10)).Select(_ => Point(random)).ToList(),
            Enumerable
                .Range(0, random.Next(0, 10))
                .Select(_ => random.Next(3) == 0 ? null : Text(random))
                .ToList(),
            counts,
            labels,
            nested,
            MaybeRef(random, () => Tree(random, 2))
        );
    }

    // ---- equality ----------------------------------------------------------------------------

    private static bool Bits(double a, double b) =>
        BitConverter.DoubleToInt64Bits(a) == BitConverter.DoubleToInt64Bits(b);

    private static bool Bits(float a, float b) =>
        BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);

    private static bool Time(DateTimeOffset a, DateTimeOffset b) =>
        a.UtcTicks == b.UtcTicks && a.Offset == b.Offset;

    internal static bool Same(Point a, Point b) => Bits(a.X, b.X) && Bits(a.Y, b.Y);

    internal static bool Same(Scalars? a, Scalars? b)
    {
        if (a is null || b is null)
            return a is null && b is null;
        return a.Flag == b.Flag
            && a.I8 == b.I8
            && a.I16 == b.I16
            && a.I32 == b.I32
            && a.I64 == b.I64
            && a.U8 == b.U8
            && a.U16 == b.U16
            && a.U32 == b.U32
            && a.U64 == b.U64
            && Bits(a.F32, b.F32)
            && Bits(a.F64, b.F64)
            && decimal.GetBits(a.Money).SequenceEqual(decimal.GetBits(b.Money))
            && a.Text == b.Text
            && a.Blob.AsSpan().SequenceEqual(b.Blob)
            && a.Memory.Span.SequenceEqual(b.Memory.Span)
            && Time(a.When, b.When)
            && a.Elapsed == b.Elapsed
            && a.Id == b.Id
            && a.Link.OriginalString == b.Link.OriginalString
            && a.Shade == b.Shade
            && a.Priority == b.Priority;
    }

    private static bool Same<T>(T? a, T? b)
        where T : struct =>
        a.HasValue == b.HasValue
        && (!a.HasValue || EqualityComparer<T>.Default.Equals(a.Value, b!.Value));

    internal static bool Same(Nullables a, Nullables b) =>
        Same(a.Flag, b.Flag)
        && Same(a.I32, b.I32)
        && Same(a.U64, b.U64)
        && (
            a.F64.HasValue == b.F64.HasValue && (!a.F64.HasValue || Bits(a.F64.Value, b.F64!.Value))
        )
        && (
            a.Money.HasValue == b.Money.HasValue
            && (
                !a.Money.HasValue
                || decimal.GetBits(a.Money.Value).SequenceEqual(decimal.GetBits(b.Money!.Value))
            )
        )
        && a.Text == b.Text
        && (
            a.Blob is null
                ? b.Blob is null
                : b.Blob is not null && a.Blob.AsSpan().SequenceEqual(b.Blob)
        )
        && (
            a.When.HasValue == b.When.HasValue
            && (!a.When.HasValue || Time(a.When.Value, b.When!.Value))
        )
        && Same(a.Elapsed, b.Elapsed)
        && Same(a.Id, b.Id)
        && a.Link?.OriginalString == b.Link?.OriginalString
        && Same(a.Shade, b.Shade)
        && (
            a.Point.HasValue == b.Point.HasValue
            && (!a.Point.HasValue || Same(a.Point.Value, b.Point!.Value))
        )
        && Same(a.Scalars, b.Scalars);

    private static bool Same(Tree? a, Tree? b)
    {
        if (a is null || b is null)
            return a is null && b is null;
        return a.Name == b.Name
            && a.Children.Count == b.Children.Count
            && a.Children.Zip(b.Children).All(pair => Same(pair.First, pair.Second));
    }

    internal static bool Same(Collections? a, Collections? b)
    {
        if (a is null || b is null)
            return a is null && b is null;
        return a.Numbers.SequenceEqual(b.Numbers)
            && a.Names.SequenceEqual(b.Names)
            && a.Points.Count == b.Points.Count
            && a.Points.Zip(b.Points).All(pair => Same(pair.First, pair.Second))
            && a.Optional.SequenceEqual(b.Optional)
            && a.Counts.Count == b.Counts.Count
            && a.Counts.All(pair => b.Counts.TryGetValue(pair.Key, out var v) && v == pair.Value)
            && a.Labels.Count == b.Labels.Count
            && a.Labels.All(pair => b.Labels.TryGetValue(pair.Key, out var v) && v == pair.Value)
            && a.Nested.Count == b.Nested.Count
            && a.Nested.All(pair =>
                b.Nested.TryGetValue(pair.Key, out var v)
                && v.Count == pair.Value.Count
                && v.Zip(pair.Value).All(p => Same(p.First, p.Second))
            )
            && Same(a.Tree, b.Tree);
    }

    internal static string Describe(Scalars value) =>
        string.Create(CultureInfo.InvariantCulture, $"{value}");
}
