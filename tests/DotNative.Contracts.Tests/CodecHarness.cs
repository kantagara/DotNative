/// <summary>
/// C# compiled together with the generated code (inside the in-memory assembly) so the generated
/// codec can be executed: <c>CodecHarness.Run()</c> returns "" or a newline-separated failure list.
/// </summary>
internal static class CodecHarness
{
    internal const string Source = """
        #nullable enable
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using DotNative.ContractSample;
        using DotNative.Plugins;
        using Codec = DotNative.Plugins.Generated.ContractTestsContractCodec;

        public static class CodecHarness
        {
            private static bool Same(object? a, object? b)
            {
                if (a is null)
                    return b is null;
                if (a is byte[] bytesA)
                    return b is byte[] bytesB && bytesA.AsSpan().SequenceEqual(bytesB);
                if (a is double doubleA)
                    return b is double doubleB && BitConverter.DoubleToInt64Bits(doubleA) == BitConverter.DoubleToInt64Bits(doubleB);
                if (a is IReadOnlyDictionary<string, object?> mapA)
                    return b is IReadOnlyDictionary<string, object?> mapB && mapA.Count == mapB.Count
                        && mapA.All(e => mapB.TryGetValue(e.Key, out var other) && Same(e.Value, other));
                if (a is IReadOnlyList<object?> listA)
                    return b is IReadOnlyList<object?> listB && listA.Count == listB.Count && listA.Zip(listB, Same).All(v => v);
                return a.Equals(b);
            }

            private static void RoundTrip<T>(List<string> errors, string name, T value, Func<T, object> write, Func<object?, string, T> read)
            {
                try
                {
                    var tree = write(value);
                    var back = read(tree, "value");
                    if (!Same(tree, write(back)))
                        errors.Add(name + ": tree changed after a round trip");
                }
                catch (Exception e)
                {
                    errors.Add(name + ": " + e.Message);
                }
            }

            private static void Fails(List<string> errors, string name, Action action, string code, string message)
            {
                try
                {
                    action();
                    errors.Add(name + ": no exception");
                }
                catch (PluginException e)
                {
                    if (e.Code != code || e.Message != message)
                        errors.Add(name + ": got " + e.Code + " '" + e.Message + "'");
                }
            }

            private static Scalars Scalars(DateTimeOffset when, double f64) =>
                new(true, sbyte.MinValue, short.MinValue, int.MinValue, long.MinValue, byte.MaxValue, ushort.MaxValue,
                    uint.MaxValue, ulong.MaxValue, float.Epsilon, f64, decimal.MinValue, "héllo \U0001F600", new byte[] { 1, 2, 3 },
                    new byte[] { 9 }, when, TimeSpan.MinValue, Guid.Parse("00112233-4455-6677-8899-aabbccddeeff"),
                    new Uri("https://example.com/a?b=c#d"), (Shade)7, Priority.High);

            public static string Run()
            {
                var errors = new List<string>();
                var scalars = Scalars(new DateTimeOffset(2024, 2, 29, 12, 0, 0, TimeSpan.FromMinutes(-330)), -0.0);
                RoundTrip(errors, "scalars", scalars, Codec.WriteScalars, Codec.ReadScalars);
                RoundTrip(errors, "scalars max date", Scalars(DateTimeOffset.MaxValue, double.NaN), Codec.WriteScalars, Codec.ReadScalars);
                RoundTrip(errors, "scalars min date", Scalars(DateTimeOffset.MinValue, double.NegativeInfinity), Codec.WriteScalars, Codec.ReadScalars);
                var nullables = new Nullables(true, int.MaxValue, ulong.MaxValue, 0.5, -1.25m, "x", new byte[0], scalars.When, TimeSpan.Zero,
                    Guid.Empty, new Uri("relative/path", UriKind.Relative), Shade.Dark, new Point(1, 2), scalars);
                RoundTrip(errors, "nullables", nullables, Codec.WriteNullables, Codec.ReadNullables);
                var nulls = new Nullables(null, null, null, null, null, null, null, null, null, null, null, null, null, null);
                RoundTrip(errors, "null nullables", nulls, Codec.WriteNullables, Codec.ReadNullables);
                var tree = new Tree("root", new[] { new Tree("a", Array.Empty<Tree>()), new Tree("b", new[] { new Tree("c", Array.Empty<Tree>()) }) });
                var collections = new Collections(new[] { 1, 2, 3 }, new[] { "x", "" }, new List<Point> { new(0, 0), new(-1, 1) },
                    new string?[] { "a", null }, new Dictionary<string, long> { ["k"] = long.MaxValue }, new Dictionary<int, string> { [-5] = "neg", [7] = "pos" },
                    new Dictionary<string, IReadOnlyList<Point>> { ["p"] = new[] { new Point(3, 4) }, ["empty"] = Array.Empty<Point>() }, tree);
                RoundTrip(errors, "collections", collections, Codec.WriteCollections, Codec.ReadCollections);
                var empty = new Collections(Array.Empty<int>(), Array.Empty<string>(), new List<Point>(), Array.Empty<string?>(),
                    new Dictionary<string, long>(), new Dictionary<int, string>(), new Dictionary<string, IReadOnlyList<Point>>(), null);
                RoundTrip(errors, "empty collections", empty, Codec.WriteCollections, Codec.ReadCollections);

                // Missing required member, wrong tag, range failure, unknown keys and defaults.
                var map = (Dictionary<string, object?>)Codec.WriteScalars(scalars);
                map.Remove("i32");
                Fails(errors, "missing required", () => Codec.ReadScalars(map, "value"), "invalid_data", "value: missing required member 'i32'");
                map = (Dictionary<string, object?>)Codec.WriteScalars(scalars);
                map["u8"] = 300L;
                Fails(errors, "range", () => Codec.ReadScalars(map, "echoScalars.value"), "invalid_data", "echoScalars.value.u8: 300 is out of range for UInt8");
                map["u8"] = 1L;
                map["flag"] = 1L;
                Fails(errors, "wrong tag", () => Codec.ReadScalars(map, "value"), "invalid_data", "value.flag: expected a boolean but found an integer");
                map["flag"] = true;
                map["extra"] = "ignored";
                map["priority"] = 201L;
                var read = Codec.ReadScalars(map, "value");
                if ((byte)read.Priority != 201)
                    errors.Add("unknown enum value was not preserved");
                var progress = Codec.ReadProgress(new Dictionary<string, object?> { ["step"] = 1L, ["total"] = 2L }, "value");
                if (progress.Message != "" || progress.Step != 1)
                    errors.Add("missing optional member did not use its default");
                var written = (Dictionary<string, object?>)Codec.WriteProgress(new Progress(1, 2, "m"));
                if (!written.ContainsKey("msg") || written.ContainsKey("message"))
                    errors.Add("[NativeName] wire name not used");
                var all = Codec.ReadNullables(new Dictionary<string, object?>(), "value");
                if (all.Flag is not null || all.Scalars is not null)
                    errors.Add("missing nullable members were not null");
                Fails(errors, "not a map", () => Codec.ReadPoint(5L, "value"), "invalid_data", "value: expected a map but found an integer");
                Fails(errors, "bad list element", () => Codec.ReadCollections(new Dictionary<string, object?> { ["numbers"] = new object?[] { 1L, "x" } }, "value"), "invalid_data", "value.numbers[1]: expected Int32 but found a string");
                return string.Join("\n", errors);
            }
        }
        """;
}
