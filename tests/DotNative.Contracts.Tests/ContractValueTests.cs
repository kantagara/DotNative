using System.Globalization;
using DotNative.Plugins;

/// <summary>Seeded round-trip property tests through PluginCodec, plus range and shape failures.</summary>
internal static class ContractValueTests
{
    private static readonly Random Rng = new(20260101);

    private static void RoundTrip<T>(
        string name,
        IEnumerable<T> values,
        Func<T, object?> write,
        Func<object?, string, T> read,
        Func<T, T, bool>? same = null
    )
    {
        same ??= (a, b) => EqualityComparer<T>.Default.Equals(a, b);
        foreach (var value in values)
        {
            var bytes = PluginCodec.Encode(write(value));
            var back = read(PluginCodec.Decode(bytes), "v");
            if (!same(value, back))
                throw new Exception($"{name}: {value} came back as {back}");
        }
    }

    private static IEnumerable<T> Random<T>(int count, Func<T> next) =>
        Enumerable.Range(0, count).Select(_ => next());

    private static long NextLong() => Rng.NextInt64(long.MinValue, long.MaxValue);

    private static double NextDouble() => BitConverter.Int64BitsToDouble(NextLong());

    private static bool SameDouble(double a, double b) =>
        BitConverter.DoubleToInt64Bits(a) == BitConverter.DoubleToInt64Bits(b)
        || (double.IsNaN(a) && double.IsNaN(b));

    private static bool SameFloat(float a, float b) =>
        BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b)
        || (float.IsNaN(a) && float.IsNaN(b));

    private static string RandomText(int length, bool nonBmp)
    {
        var builder = new System.Text.StringBuilder();
        while (builder.Length < length)
        {
            var scalar =
                nonBmp && Rng.Next(4) == 0
                    ? Rng.Next(0x10000, 0x10FFFF + 1)
                    : Rng.Next(0x20, 0xD7FF);
            builder.Append(char.ConvertFromUtf32(scalar));
        }
        return builder.ToString();
    }

    private static NativeChannelException Fails(Action action, string message)
    {
        var error = Check.Throws<NativeChannelException>(action);
        Check.Equal("invalid_data", error.Code, "error code");
        Check.Equal(message, error.Message, "error message");
        return error;
    }

    internal static void Register(Action<string, Action> run)
    {
        run(
            "round trip bool",
            () => RoundTrip("bool", [true, false], ContractValue.WriteBool, ContractValue.ReadBool)
        );
        run(
            "round trip signed integers, boundaries and random values",
            () =>
            {
                RoundTrip(
                    "i8",
                    new sbyte[] { sbyte.MinValue, -1, 0, 1, sbyte.MaxValue }.Concat(
                        Random(100, () => (sbyte)Rng.Next(-128, 128))
                    ),
                    ContractValue.WriteI8,
                    ContractValue.ReadI8
                );
                RoundTrip(
                    "i16",
                    new short[] { short.MinValue, -1, 0, 1, short.MaxValue }.Concat(
                        Random(100, () => (short)Rng.Next(short.MinValue, short.MaxValue + 1))
                    ),
                    ContractValue.WriteI16,
                    ContractValue.ReadI16
                );
                RoundTrip(
                    "i32",
                    new[] { int.MinValue, -1, 0, 1, int.MaxValue }.Concat(
                        Random(200, () => Rng.Next(int.MinValue, int.MaxValue))
                    ),
                    ContractValue.WriteI32,
                    ContractValue.ReadI32
                );
                RoundTrip(
                    "i64",
                    new[] { long.MinValue, -1, 0, 1, long.MaxValue }.Concat(Random(200, NextLong)),
                    ContractValue.WriteI64,
                    ContractValue.ReadI64
                );
            }
        );
        run(
            "round trip unsigned integers, boundaries and random values (u64 uses the bit pattern)",
            () =>
            {
                RoundTrip(
                    "u8",
                    Enumerable.Range(0, 256).Select(i => (byte)i),
                    ContractValue.WriteU8,
                    ContractValue.ReadU8
                );
                RoundTrip(
                    "u16",
                    new ushort[] { 0, 1, ushort.MaxValue }.Concat(
                        Random(100, () => (ushort)Rng.Next(0, 65536))
                    ),
                    ContractValue.WriteU16,
                    ContractValue.ReadU16
                );
                RoundTrip(
                    "u32",
                    new[] { 0u, 1u, uint.MaxValue }.Concat(
                        Random(200, () => (uint)Rng.NextInt64(0, uint.MaxValue + 1L))
                    ),
                    ContractValue.WriteU32,
                    ContractValue.ReadU32
                );
                RoundTrip(
                    "u64",
                    new ulong[]
                    {
                        0ul,
                        1ul,
                        long.MaxValue,
                        (ulong)long.MaxValue + 1,
                        ulong.MaxValue,
                    }.Concat(Random(200, () => unchecked((ulong)NextLong()))),
                    ContractValue.WriteU64,
                    ContractValue.ReadU64
                );
                Check.Equal(
                    -1L,
                    (long)ContractValue.WriteU64(ulong.MaxValue),
                    "u64 max is the two's-complement bit pattern"
                );
            }
        );
        run(
            "round trip f32 and f64, including NaN, infinities, -0.0 and subnormals",
            () =>
            {
                double[] specials =
                [
                    0.0,
                    -0.0,
                    double.NaN,
                    double.PositiveInfinity,
                    double.NegativeInfinity,
                    double.Epsilon,
                    double.MaxValue,
                    double.MinValue,
                    1.0 / 3,
                ];
                RoundTrip(
                    "f64",
                    specials.Concat(Random(300, NextDouble)),
                    ContractValue.WriteF64,
                    ContractValue.ReadF64,
                    SameDouble
                );
                float[] floats =
                [
                    0f,
                    -0f,
                    float.NaN,
                    float.PositiveInfinity,
                    float.NegativeInfinity,
                    float.Epsilon,
                    float.MaxValue,
                    float.MinValue,
                    0.1f,
                ];
                RoundTrip(
                    "f32",
                    floats.Concat(
                        Random(
                            300,
                            () =>
                                BitConverter.Int32BitsToSingle(Rng.Next(int.MinValue, int.MaxValue))
                        )
                    ),
                    ContractValue.WriteF32,
                    ContractValue.ReadF32,
                    SameFloat
                );
                Check.True(
                    double.IsNegative((double)ContractValue.WriteF64(-0.0)),
                    "-0.0 keeps its sign"
                );
                Check.Equal(5.0, ContractValue.ReadF64(5L, "v"), "f64 accepts tag 3");
                Check.Equal(5f, ContractValue.ReadF32(5L, "v"), "f32 accepts tag 3");
            }
        );
        run(
            "round trip decimal: extremes, scale and random bit patterns",
            () =>
            {
                var values = new List<decimal>
                {
                    0m,
                    1m,
                    -1m,
                    1.10m,
                    1.1m,
                    100m,
                    0.0000000000000000000000000001m,
                    decimal.MaxValue,
                    decimal.MinValue,
                    -0.0m,
                    1.000000000000000000000000000m,
                };
                values.AddRange(
                    Random(
                        300,
                        () =>
                            new decimal(
                                Rng.Next(),
                                Rng.Next(),
                                Rng.Next(),
                                Rng.Next(2) == 0,
                                (byte)Rng.Next(0, 29)
                            )
                    )
                );
                RoundTrip(
                    "decimal",
                    values,
                    ContractValue.WriteDecimal,
                    ContractValue.ReadDecimal,
                    (a, b) => a == b && a.Scale == b.Scale
                ); // a negative zero decimal reads back as +0 with the same scale
                Check.Equal(
                    "1.10",
                    (string)ContractValue.WriteDecimal(1.10m),
                    "invariant text keeps scale"
                );
                var previous = CultureInfo.CurrentCulture;
                try
                {
                    CultureInfo.CurrentCulture = new CultureInfo("de-DE");
                    Check.Equal(
                        "-1234.5",
                        (string)ContractValue.WriteDecimal(-1234.5m),
                        "culture invariant"
                    );
                    Check.Equal(
                        1234.5m,
                        ContractValue.ReadDecimal("1234.5", "v"),
                        "culture invariant read"
                    );
                }
                finally
                {
                    CultureInfo.CurrentCulture = previous;
                }
                Check.Equal(100000m, ContractValue.ReadDecimal("1e5", "v"), "exponent accepted");
            }
        );
        run(
            "round trip strings: empty, long, non-BMP",
            () =>
            {
                var values = new List<string>
                {
                    "",
                    " ",
                    "a",
                    "\0",
                    "é中\U0001F600\U0001D11E",
                    new string('x', 100_000),
                    string.Concat(Enumerable.Repeat("\U0001F600", 50_000)),
                };
                values.AddRange(Random(100, () => RandomText(Rng.Next(0, 200), true)));
                RoundTrip("string", values, ContractValue.WriteString, ContractValue.ReadString);
            }
        );
        run(
            "round trip bytes and ReadOnlyMemory<byte>: empty, large, random",
            () =>
            {
                var values = new List<byte[]>
                {
                    Array.Empty<byte>(),
                    new byte[] { 0 },
                    new byte[] { 255, 0, 128 },
                    new byte[500_000],
                };
                values.AddRange(
                    Random(
                        50,
                        () =>
                        {
                            var data = new byte[Rng.Next(0, 300)];
                            Rng.NextBytes(data);
                            return data;
                        }
                    )
                );
                RoundTrip(
                    "bytes",
                    values,
                    ContractValue.WriteBytes,
                    ContractValue.ReadBytes,
                    (a, b) => a.AsSpan().SequenceEqual(b)
                );
                RoundTrip(
                    "memory",
                    values.Select(v => new ReadOnlyMemory<byte>(v)),
                    ContractValue.WriteMemory,
                    ContractValue.ReadMemory,
                    (a, b) => a.Span.SequenceEqual(b.Span)
                );
            }
        );
        run(
            "round trip DateTimeOffset: min, max, all offsets, random",
            () =>
            {
                var values = new List<DateTimeOffset>
                {
                    DateTimeOffset.MinValue,
                    DateTimeOffset.MaxValue,
                    DateTimeOffset.UnixEpoch,
                    new(2024, 2, 29, 23, 59, 59, TimeSpan.FromHours(14)),
                    new(1, 1, 1, 14, 0, 0, TimeSpan.FromHours(14)),
                    new(9999, 12, 31, 0, 0, 0, TimeSpan.FromHours(-14)),
                    new(2020, 1, 1, 0, 0, 0, TimeSpan.FromMinutes(-330)),
                };
                values.AddRange(
                    Random(
                        300,
                        () =>
                            new DateTimeOffset(
                                Rng.NextInt64(
                                    TimeSpan.TicksPerDay * 2,
                                    DateTime.MaxValue.Ticks - TimeSpan.TicksPerDay * 2
                                ),
                                TimeSpan.FromMinutes(Rng.Next(-840, 841))
                            )
                    )
                );
                RoundTrip(
                    "datetime",
                    values,
                    ContractValue.WriteDateTime,
                    ContractValue.ReadDateTime,
                    (a, b) => a.UtcTicks == b.UtcTicks && a.Offset == b.Offset && a.Ticks == b.Ticks
                );
                var wire = (object?[])
                    ContractValue.WriteDateTime(
                        DateTimeOffset.UnixEpoch.ToOffset(TimeSpan.FromMinutes(90))
                    );
                Check.Equal(0L, (long)wire[0]!, "epoch ticks");
                Check.Equal(90L, (long)wire[1]!, "offset minutes");
            }
        );
        run(
            "round trip TimeSpan: min, max, random",
            () =>
            {
                var values = new List<TimeSpan>
                {
                    TimeSpan.MinValue,
                    TimeSpan.MaxValue,
                    TimeSpan.Zero,
                    TimeSpan.FromTicks(1),
                    TimeSpan.FromTicks(-1),
                };
                values.AddRange(Random(200, () => TimeSpan.FromTicks(NextLong())));
                RoundTrip(
                    "duration",
                    values,
                    ContractValue.WriteDuration,
                    ContractValue.ReadDuration
                );
            }
        );
        run(
            "round trip Guid and Uri",
            () =>
            {
                RoundTrip(
                    "guid",
                    new[] { Guid.Empty, new Guid("FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF") }.Concat(
                        Random(100, Guid.NewGuid)
                    ),
                    ContractValue.WriteGuid,
                    ContractValue.ReadGuid
                );
                Check.Equal(
                    Guid.Parse("00112233-4455-6677-8899-aabbccddeeff").ToString("D"),
                    (string)
                        ContractValue.WriteGuid(Guid.Parse("00112233-4455-6677-8899-AABBCCDDEEFF")),
                    "lowercase D format"
                );
                RoundTrip(
                    "uri",
                    new[]
                    {
                        new Uri("https://example.com/a?b=c#d"),
                        new Uri("relative/path?x", UriKind.Relative),
                        new Uri("file:///tmp/x y"),
                        new Uri("HTTP://EXAMPLE.com/%7Efoo"),
                    },
                    ContractValue.WriteUri,
                    ContractValue.ReadUri,
                    (a, b) => a.OriginalString == b.OriginalString
                );
            }
        );
        run(
            "round trip lists, arrays and maps with nulls, nesting and empty collections",
            () =>
            {
                Func<object?, string, int?> readNullable = (v, p) =>
                    v is null ? null : ContractValue.ReadI32(v, p);
                Func<int?, object?> writeNullable = v =>
                    v.HasValue ? ContractValue.WriteI32(v.Value) : null;
                var lists = new List<List<int?>>
                {
                    new(),
                    new() { null },
                    new() { 1, null, 3 },
                    new(Enumerable.Range(0, 4096).Select(i => (int?)i)),
                };
                RoundTrip(
                    "list",
                    lists,
                    v => ContractValue.WriteList(v, writeNullable),
                    (v, p) => ContractValue.ReadList(v, p, readNullable),
                    (a, b) => a.SequenceEqual(b)
                );
                RoundTrip(
                    "array",
                    lists.Select(l => l.ToArray()),
                    v => ContractValue.WriteList(v, writeNullable),
                    (v, p) => ContractValue.ReadArray(v, p, readNullable),
                    (a, b) => a.SequenceEqual(b)
                );
                var nested = new List<List<List<string>>>
                {
                    new(),
                    new() { new() },
                    new()
                    {
                        new() { "a" },
                        new(),
                        new() { "b", "c" },
                    },
                };
                RoundTrip<List<List<string>>>(
                    "nested list",
                    nested,
                    v =>
                        ContractValue.WriteList(
                            v,
                            l => ContractValue.WriteList(l, ContractValue.WriteString)
                        ),
                    (v, p) =>
                        ContractValue.ReadList(
                            v,
                            p,
                            (iv, ip) => ContractValue.ReadList(iv, ip, ContractValue.ReadString)
                        ),
                    (a, b) =>
                        a.Count == b.Count && a.Zip(b).All(x => x.First.SequenceEqual(x.Second))
                );
                var stringMaps = new List<Dictionary<string, long>>
                {
                    new(),
                    new() { ["a"] = 1 },
                    new() { [""] = long.MinValue, ["\U0001F600"] = long.MaxValue },
                };
                RoundTrip(
                    "string map",
                    stringMaps,
                    v => ContractValue.WriteStringMap(v, ContractValue.WriteI64),
                    (v, p) => ContractValue.ReadStringMap(v, p, ContractValue.ReadI64),
                    (a, b) => a.Count == b.Count && a.All(e => b[e.Key] == e.Value)
                );
                var intMaps = new List<Dictionary<int, string>>
                {
                    new(),
                    new()
                    {
                        [int.MinValue] = "min",
                        [-1] = "neg",
                        [0] = "zero",
                        [int.MaxValue] = "max",
                    },
                };
                RoundTrip(
                    "int map",
                    intMaps,
                    v =>
                        ContractValue.WriteMap(
                            v,
                            ContractValue.WriteKeyI32,
                            ContractValue.WriteString
                        ),
                    (v, p) =>
                        ContractValue.ReadMap(
                            v,
                            p,
                            ContractValue.ReadKeyI32,
                            ContractValue.ReadString
                        ),
                    (a, b) => a.Count == b.Count && a.All(e => b[e.Key] == e.Value)
                );
                var u64Maps = new List<Dictionary<ulong, bool>>
                {
                    new()
                    {
                        [ulong.MaxValue] = true,
                        [0] = false,
                        [1UL << 63] = true,
                    },
                };
                RoundTrip(
                    "u64 map",
                    u64Maps,
                    v =>
                        ContractValue.WriteMap(
                            v,
                            ContractValue.WriteKeyU64,
                            ContractValue.WriteBool
                        ),
                    (v, p) =>
                        ContractValue.ReadMap(
                            v,
                            p,
                            ContractValue.ReadKeyU64,
                            ContractValue.ReadBool
                        ),
                    (a, b) => a.Count == b.Count && a.All(e => b[e.Key] == e.Value)
                );
                var map =
                    (IReadOnlyDictionary<string, object?>)
                        ContractValue.WriteMap(
                            new Dictionary<sbyte, int> { [-128] = 1 },
                            ContractValue.WriteKeyI8,
                            ContractValue.WriteI32
                        );
                Check.True(map.ContainsKey("-128"), "integer keys are invariant decimal strings");
            }
        );
        run(
            "round trip randomized composite tree through PluginCodec",
            () =>
            {
                for (var i = 0; i < 100; i++)
                {
                    var value = new List<Dictionary<string, List<double>>>();
                    for (var a = Rng.Next(0, 5); a > 0; a--)
                    {
                        var entry = new Dictionary<string, List<double>>();
                        for (var b = Rng.Next(0, 5); b > 0; b--)
                            entry[RandomText(Rng.Next(1, 8), true)] = Random(
                                    Rng.Next(0, 6),
                                    NextDouble
                                )
                                .ToList();
                        value.Add(entry);
                    }
                    RoundTrip(
                        "composite",
                        [value],
                        v =>
                            ContractValue.WriteList(
                                v,
                                m =>
                                    ContractValue.WriteStringMap(
                                        m,
                                        l => ContractValue.WriteList(l, ContractValue.WriteF64)
                                    )
                            ),
                        (v, p) =>
                            ContractValue.ReadList(
                                v,
                                p,
                                (mv, mp) =>
                                    ContractValue.ReadStringMap(
                                        mv,
                                        mp,
                                        (lv, lp) =>
                                            ContractValue.ReadList(lv, lp, ContractValue.ReadF64)
                                    )
                            ),
                        (a, b) =>
                            a.Count == b.Count
                            && a.Zip(b)
                                .All(x =>
                                    x.First.Count == x.Second.Count
                                    && x.First.All(e =>
                                        x.Second[e.Key]
                                            .Zip(e.Value)
                                            .All(d => SameDouble(d.First, d.Second))
                                    )
                                    && x.First.All(e => x.Second[e.Key].Count == e.Value.Count)
                                )
                    );
                }
            }
        );

        run(
            "integer range failures name the path and type",
            () =>
            {
                Fails(
                    () => ContractValue.ReadU8(300L, "echoScalars.value.u8"),
                    "echoScalars.value.u8: 300 is out of range for UInt8"
                );
                Fails(() => ContractValue.ReadU8(-1L, "v"), "v: -1 is out of range for UInt8");
                Fails(() => ContractValue.ReadI8(128L, "v"), "v: 128 is out of range for Int8");
                Fails(() => ContractValue.ReadI8(-129L, "v"), "v: -129 is out of range for Int8");
                Fails(
                    () => ContractValue.ReadI16(32768L, "v"),
                    "v: 32768 is out of range for Int16"
                );
                Fails(
                    () => ContractValue.ReadU16(65536L, "v"),
                    "v: 65536 is out of range for UInt16"
                );
                Fails(
                    () => ContractValue.ReadI32((long)int.MaxValue + 1, "v"),
                    "v: 2147483648 is out of range for Int32"
                );
                Fails(
                    () => ContractValue.ReadI32((long)int.MinValue - 1, "v"),
                    "v: -2147483649 is out of range for Int32"
                );
                Fails(() => ContractValue.ReadU32(-1L, "v"), "v: -1 is out of range for UInt32");
                Fails(
                    () => ContractValue.ReadU32(uint.MaxValue + 1L, "v"),
                    "v: 4294967296 is out of range for UInt32"
                );
                Fails(
                    () => ContractValue.ReadKeyI32("2147483648", "v"),
                    "v: 2147483648 is out of range for Int32"
                );
                Fails(
                    () => ContractValue.ReadKeyU64("-1", "v"),
                    "v: map key '-1' is not a valid UInt64"
                );
                Fails(
                    () => ContractValue.ReadKeyI16("x", "v"),
                    "v: map key 'x' is not a valid Int16"
                );
            }
        );
        run(
            "wrong tags are rejected with the found kind",
            () =>
            {
                Fails(
                    () => ContractValue.ReadI32("1", "v"),
                    "v: expected Int32 but found a string"
                );
                Fails(
                    () => ContractValue.ReadI32(1.5, "v"),
                    "v: expected Int32 but found a floating-point number"
                );
                Fails(() => ContractValue.ReadI32(null, "v"), "v: expected Int32 but found null");
                Fails(
                    () => ContractValue.ReadU64(true, "v"),
                    "v: expected UInt64 but found a boolean"
                );
                Fails(
                    () => ContractValue.ReadBool(1L, "v"),
                    "v: expected a boolean but found an integer"
                );
                Fails(
                    () => ContractValue.ReadString(1L, "v"),
                    "v: expected a string but found an integer"
                );
                Fails(
                    () => ContractValue.ReadString(null, "v"),
                    "v: expected a string but found null"
                );
                Fails(
                    () => ContractValue.ReadF64("1.5", "v"),
                    "v: expected Double but found a string"
                );
                Fails(() => ContractValue.ReadF32(null, "v"), "v: expected Float but found null");
                Fails(
                    () => ContractValue.ReadBytes("x", "v"),
                    "v: expected bytes but found a string"
                );
                Fails(
                    () => ContractValue.ReadRecord(new object?[0], "v"),
                    "v: expected a map but found a list"
                );
                Fails(
                    () =>
                        ContractValue.ReadList(
                            new Dictionary<string, object?>(),
                            "v",
                            ContractValue.ReadI32
                        ),
                    "v: expected a list but found a map"
                );
                Fails(
                    () => ContractValue.ReadStringMap(new object?[0], "v", ContractValue.ReadI32),
                    "v: expected a map but found a list"
                );
                Fails(
                    () => ContractValue.ReadDecimal(1L, "v"),
                    "v: expected a decimal string but found an integer"
                );
                Fails(
                    () => ContractValue.ReadDecimal("abc", "v"),
                    "v: 'abc' is not a valid decimal"
                );
                Fails(
                    () => ContractValue.ReadDecimal("1,5", "v"),
                    "v: '1,5' is not a valid decimal"
                );
                Fails(
                    () => ContractValue.ReadGuid("not-a-guid", "v"),
                    "v: 'not-a-guid' is not a valid GUID"
                );
                Fails(
                    () => ContractValue.ReadGuid("{00112233-4455-6677-8899-aabbccddeeff}", "v"),
                    "v: '{00112233-4455-6677-8899-aabbccddeeff}' is not a valid GUID"
                );
                Fails(
                    () => ContractValue.ReadUri(null, "v"),
                    "v: expected a URI string but found null"
                );
            }
        );
        run(
            "date and time shape failures",
            () =>
            {
                Fails(
                    () => ContractValue.ReadDateTime(1L, "v"),
                    "v: expected a [ticks, offsetMinutes] list but found an integer"
                );
                Fails(
                    () => ContractValue.ReadDateTime(new object?[] { 1L }, "v"),
                    "v: expected a [ticks, offsetMinutes] list but found a list"
                );
                Fails(
                    () => ContractValue.ReadDateTime(new object?[] { "x", 0L }, "v"),
                    "v[0]: expected Int64 but found a string"
                );
                Fails(
                    () => ContractValue.ReadDateTime(new object?[] { 0L, 841L }, "v"),
                    "v[1]: 841 is not a valid UTC offset in minutes"
                );
                Fails(
                    () => ContractValue.ReadDateTime(new object?[] { long.MaxValue, 0L }, "v"),
                    "v[0]: 9223372036854775807 is outside the supported date range"
                );
                Fails(
                    () => ContractValue.ReadDateTime(new object?[] { long.MinValue, 0L }, "v"),
                    "v[0]: -9223372036854775808 is outside the supported date range"
                );
                Fails(
                    () =>
                        ContractValue.ReadDateTime(
                            new object?[] { -621355968000000000L, -1L },
                            "v"
                        ),
                    "v: the local time is outside the supported date range"
                );
                Fails(
                    () => ContractValue.ReadDuration("x", "v"),
                    "v: expected Int64 but found a string"
                );
            }
        );
        run(
            "missing required members and arguments",
            () =>
            {
                var map = new Dictionary<string, object?> { ["present"] = null };
                Check.Equal<object?>(
                    null,
                    ContractValue.RequiredMember(map, "present", "v"),
                    "present null member"
                );
                Fails(
                    () => ContractValue.RequiredMember(map, "missing", "echoScalars.value"),
                    "echoScalars.value: missing required member 'missing'"
                );
                Fails(
                    () => ContractValue.RequiredArgument(map, "missing", "add"),
                    "add: missing required argument 'missing'"
                );
            }
        );
        run(
            "element paths include list indexes and map keys",
            () =>
            {
                Fails(
                    () =>
                        ContractValue.ReadList(
                            new object?[] { 1L, 2L, "x" },
                            "v.items",
                            ContractValue.ReadI32
                        ),
                    "v.items[2]: expected Int32 but found a string"
                );
                Fails(
                    () =>
                        ContractValue.ReadStringMap(
                            new Dictionary<string, object?> { ["k"] = 300L },
                            "v",
                            ContractValue.ReadU8
                        ),
                    "v[\"k\"]: 300 is out of range for UInt8"
                );
                Fails(
                    () =>
                        ContractValue.ReadMap(
                            new Dictionary<string, object?> { ["abc"] = 1L },
                            "v",
                            ContractValue.ReadKeyI32,
                            ContractValue.ReadI32
                        ),
                    "v[\"abc\"]: map key 'abc' is not a valid Int32"
                );
                Check.Equal("v.a", ContractValue.Child("v", "a"));
                Check.Equal("a", ContractValue.Child("", "a"));
                Check.Equal("v[3]", ContractValue.Index("v", 3));
            }
        );
    }
}
