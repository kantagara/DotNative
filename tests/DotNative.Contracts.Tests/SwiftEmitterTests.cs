using System.Diagnostics;
using DotNative.Contracts;

/// <summary>Swift emitter: golden equality, a torture contract, keyword and literal rendering.</summary>
internal static class SwiftEmitterTests
{
    private const string TortureSource = """
        #nullable enable
        using System;
        using System.Collections.Generic;
        using System.Threading;
        using System.Threading.Tasks;
        using DotNative.Plugins;

        namespace Torture;

        public enum Wide : long { Small = -5, Zero = 0, Big = 9000000000 }
        public enum Huge : ulong { None = 0, Max = 18446744073709551615 }
        public enum Signed : sbyte { Neg = -1, Pos = 1 }
        public enum Words { Default = 0, In = 1, Unknown = 2, Raw = 3, Class = 4, Alias = 1, Decode = 5 }
        public enum Empties { }

        public readonly record struct Pair(int Left, int Right);
        public readonly record struct Wrapper(Pair Inner, string? Name, Uri? Link, Words Word);
        public sealed record Empty();
        public sealed record KeywordRecord(
            int Class, string Func, bool Default, [property: NativeName("in")] int Inside,
            string Self, int ChannelValue, [property: NativeName("my-name")] int Dashed, [property: NativeName("9lives")] int Digits);
        public sealed record Defaults(
            int A = 5, string B = "x\"y\\z\n", Words C = Words.Class, double D = -1.5, Pair E = default,
            string? F = null, decimal G = 1.50m, float H = float.PositiveInfinity, long I = -9, ulong J = 18446744073709551615);
        public sealed record Everything(
            List<bool> Bools, int[] Ints, IReadOnlyList<ulong> Ulongs, IEnumerable<float> Floats,
            IReadOnlyCollection<decimal> Decimals, IList<DateTimeOffset> Whens, List<TimeSpan> Spans,
            List<Guid> Guids, List<Uri> Links, List<Wide> Wides, List<Pair> Pairs, List<string?> Maybe,
            Dictionary<string, decimal> ByName, IDictionary<long, Guid> ById, IReadOnlyDictionary<ushort, Uri?> ByShort,
            Dictionary<sbyte, List<Wide?>> Deep, List<List<int?>> Matrix, Dictionary<string, Dictionary<int, Pair>> Table,
            Huge Huge, Signed Signed, Empties Nothing, Empty Empty, Wrapper? Wrapped, int[]? OptionalInts, List<Pair>? OptionalPairs,
            Dictionary<string, int>? OptionalMap, Dictionary<byte, string> ByByte, Dictionary<ulong, string> ByUlong);

        [NativeError("torture.not_found")] public sealed partial class TortureNotFoundException : NativeChannelException;
        [NativeError("torture.bad.request")] public sealed partial class BadRequestError : NativeChannelException;
        [NativeError("torture.plain")] public sealed partial class Plain : NativeChannelException;

        [NativeChannel("torture.all", Version = 3)]
        [NativeThrows(typeof(TortureNotFoundException))]
        public interface ITortureApi
        {
            void Nothing();
            int Zero();
            [NativeMethod("nothingLater")] Task NothingAsync();
            [NativeMethod("zeroLater")] Task<int> ZeroAsync();
            bool Flip(bool v);
            sbyte I8(sbyte v);
            short I16(short v);
            int I32(int v);
            long I64(long v);
            byte U8(byte v);
            ushort U16(ushort v);
            uint U32(uint v);
            ulong U64(ulong v);
            float F32(float v);
            double F64(double v);
            decimal Money(decimal v);
            string Text(string v);
            byte[] Blob(byte[] v);
            ReadOnlyMemory<byte> Memory(ReadOnlyMemory<byte> v);
            DateTimeOffset When(DateTimeOffset v);
            TimeSpan Span(TimeSpan v);
            Guid Id(Guid v);
            Uri Link(Uri v);
            Wide WideEcho(Wide v);
            Huge HugeEcho(Huge v);
            Words WordsEcho(Words v);
            Wrapper Wrap(Wrapper v);
            Empty EmptyRecord(Empty v);
            Everything EverythingEcho(Everything v);
            [NativeMethod("everythingLater")] Task<Everything?> EverythingAsync(Everything? v);
            ValueTask<List<Pair>> PairsAsync(List<Pair> v);
            ValueTask ValueTaskNothing();
            string Literals(
                int a = 5, long b = -7, uint c = 4000000000, ulong d = 18446744073709551615, float e = 1.5f, double f = 2.25,
                decimal g = 1.50m, bool h = true, string i = "q\"uote\\ \n\t\r \u0001 \u00e9 \U0001F600", string? j = null,
                Words k = Words.Class, Wide? l = null, Pair m = default, Wrapper? n = null, int[]? o = null, double p = double.NaN,
                float q = float.NegativeInfinity, byte[]? r = null, Guid s = default, DateTimeOffset t = default, TimeSpan u = default,
                Words? w = Words.In, Defaults? x = null, sbyte y = -128, string z = "");
            [NativeMethod("switch")] int Switch(int @class, int @default, int @in, string @where, int self, int @return, int @true);
            [NativeMethod("default")] void DefaultMethod();
            [NativeMethod("init")] int InitMethod();
            int Contract(int contract, int implementation, int _impl);
            [NativeMethod("spaced-name")] int Spaced([NativeName("a b")] int ab, [NativeName("sink")] int sink);
            KeywordRecord Keywords(KeywordRecord v);
            Defaults? DefaultsRecord(Defaults? v = null);
            [NativeThrows(typeof(BadRequestError))] [NativeThrows(typeof(Plain))] Task<int> ThrowsAsync(int v, CancellationToken cancellationToken);
            [Background] Task<int> BackgroundAsync(int v = 1);
            [Background] Task BackgroundVoid();
            [MainThread] ValueTask<int?> MainValue(CancellationToken cancellationToken = default);
            [NativeMethod("pairStream")] IAsyncEnumerable<Pair> Pairs(int sink, CancellationToken cancellationToken = default);
            IAsyncEnumerable<int?> Optionals(CancellationToken cancellationToken = default);
            IAsyncEnumerable<List<Wide>> Lists(string s = "x", CancellationToken cancellationToken = default);
            [Background] IAsyncEnumerable<string> BackgroundStream();
        }

        [NativeChannel("torture.background", Version = 1)]
        [Background]
        public interface ITortureBackground
        {
            Task<int> Compute(int v);
            [MainThread] Task<int> OnMain(int v);
            IAsyncEnumerable<int> Ticks(CancellationToken cancellationToken);
        }

        [NativeChannel("torture.empty", Version = 1)]
        public interface ITortureEmpty { }

        [NativeCallback("torture.host", Version = 2)]
        [Background]
        public interface ITortureHost
        {
            int SumAny(int a, int b);
            void Ping();
            [MainThread] string Main(Pair pair, Words w = Words.Raw);
            [MainThread] void MainVoid();
            Task<Wrapper?> AskAsync(Wrapper v, CancellationToken cancellationToken = default);
            ValueTask<int> CountAsync(int contract = 3);
            Task VoidAsync(string @class = "a\\b");
            [NativeMethod("default")] Task<List<Pair>> ListAsync(Dictionary<string, Pair> m);
            Task<Everything> BigAsync(Everything v);
            [NativeThrows(typeof(TortureNotFoundException))] int Throwing();
        }

        [NativeCallback("torture.host.main", Version = 1)]
        public interface ITortureMainHost
        {
            Pair Midpoint(Pair a, Pair b);
        }
        """;

    private static AnalysisResult Analyze(string source)
    {
        var sources = new List<(string Name, string Text)>();
        sources.Add(("Torture.cs", source));
        var compilation = TestCompilation.Create(sources);
        return ContractAnalysis.Analyze(compilation);
    }

    private static string Render(AnalysisResult analysis)
    {
        var diagnostics = analysis.Diagnostics.Select(ContractDiagnostics.Format).ToList();
        Check.Sequence([], diagnostics, "analysis diagnostics");
        return SwiftEmitter.Render(analysis.Set);
    }

    private static string GoldenPath =>
        Path.Combine(
            Check.RepositoryRoot,
            "tests",
            "native",
            "contracts",
            "golden",
            "Contracts.g.swift"
        );

    /// <summary>Runs swiftc; null when it is unavailable.</summary>
    internal static (int Code, string Output)? Swiftc(IEnumerable<string> arguments)
    {
        try
        {
            var start = new ProcessStartInfo("xcrun")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            start.ArgumentList.Add("swiftc");
            foreach (var argument in arguments)
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            process.WaitForExit();
            return (process.ExitCode, output.Result + error.Result);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    internal static string? SdkPath(string sdk)
    {
        try
        {
            var start = new ProcessStartInfo("xcrun")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            foreach (var argument in new[] { "--sdk", sdk, "--show-sdk-path" })
                start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode == 0 ? output.Trim() : null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>Type-checks the SDK sources together with <paramref name="generated"/>; prints SKIP when swiftc is missing.</summary>
    private static void TypeCheck(string name, string generated)
    {
        if (!OperatingSystem.IsMacOS() || Swiftc(["--version"]) is not { Code: 0 })
        {
            Console.WriteLine($"SKIP {name}: swiftc is not available on this machine");
            return;
        }
        var directory = Path.Combine(
            Path.GetTempPath(),
            "dotnative-swift-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(directory);
        try
        {
            var file = Path.Combine(directory, "Contracts.g.swift");
            File.WriteAllText(file, generated);
            var sdkFiles = Directory
                .GetFiles(
                    Path.Combine(Check.RepositoryRoot, "native", "plugins", "apple"),
                    "*.swift"
                )
                .Order(StringComparer.Ordinal)
                .ToList();
            var targets = new List<string[]> { Array.Empty<string>() };
            if (SdkPath("iphonesimulator") is { Length: > 0 } sdk)
                targets.Add(["-target", "arm64-apple-ios16.0-simulator", "-sdk", sdk]);
            foreach (var target in targets)
            {
                var arguments = new List<string>
                {
                    "-typecheck",
                    "-swift-version",
                    "5",
                    "-parse-as-library",
                };
                arguments.AddRange(target);
                arguments.AddRange(sdkFiles);
                arguments.Add(file);
                var result = Swiftc(arguments)!.Value;
                Check.True(
                    result.Code == 0,
                    $"swiftc -typecheck ({(target.Length == 0 ? "host" : target[1])}) failed:\n{result.Output}"
                );
                Check.True(
                    !result.Output.Contains("warning:"),
                    $"swiftc -typecheck reported warnings:\n{result.Output}"
                );
            }
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    internal static void Register(Action<string, Action> run)
    {
        run(
            "swift emitter: reference contract equals the golden",
            () =>
            {
                var set = SnapshotTests.ReferenceAnalysis().Set;
                var expected = File.ReadAllText(GoldenPath).Replace("\r\n", "\n");
                var actual = SwiftEmitter.Render(set);
                if (Environment.GetEnvironmentVariable("UPDATE_GOLDEN") == "1")
                    File.WriteAllText(GoldenPath, actual);
                else
                    Check.Equal(expected, actual, "Contracts.g.swift");
                Check.Equal("45efeb0992b0c1a3", set.Contracts[0].Hash, "reference channel hash");
                Check.Equal("6901a07a9c0951ac", set.Contracts[1].Hash, "reference host hash");
            }
        );
        run(
            "swift emitter: golden type-checks with the SDK",
            () => TypeCheck("golden", File.ReadAllText(GoldenPath))
        );
        run(
            "swift emitter: emits for existing platform directories only",
            () =>
            {
                var set = SnapshotTests.ReferenceAnalysis().Set;
                var emitter = new SwiftEmitter();
                NativeEmitContext Context(params string[] present) =>
                    new("/p", null, d => present.Contains(d), "Sample");
                Check.Sequence(
                    [
                        "Platform/iOS/Sample.Contracts.g.swift",
                        "Platform/Mac/Sample.Contracts.g.swift",
                    ],
                    emitter
                        .Emit(set, Context("Platform/iOS", "Platform/Mac", "Platform/Android"))
                        .Select(f => f.RelativePath)
                );
                var ios = emitter.Emit(set, Context("Platform/iOS"));
                Check.Equal(1, ios.Count, "iOS only");
                Check.Equal(
                    0,
                    emitter.Emit(set, Context("Platform/Android")).Count,
                    "no Apple dir"
                );
                var both = emitter.Emit(set, Context("Platform/iOS", "Platform/Mac"));
                Check.Equal(both[0].Content, both[1].Content, "identical content");
                Check.True(!both[0].Content.Contains('\r'), "LF only");
            }
        );
        run(
            "swift emitter: torture contract snapshot",
            () => Check.Snapshot("Torture.swift.txt", Render(Analyze(TortureSource)))
        );
        run(
            "swift emitter: torture contract type-checks with the SDK",
            () => TypeCheck("torture", Render(Analyze(TortureSource)))
        );
        run(
            "swift emitter: output is deterministic",
            () =>
            {
                Check.Equal(
                    Render(Analyze(TortureSource)),
                    Render(Analyze(TortureSource)),
                    "two runs"
                );
            }
        );
        run(
            "swift emitter: callbacks-only and channel-only projects",
            () =>
            {
                var callbackOnly = Render(
                    Analyze(
                        """
                        using System.Threading.Tasks;
                        using DotNative.Plugins;
                        namespace C;
                        public readonly record struct P(int X);
                        [NativeCallback("c.host", Version = 1)] public interface IHost { int Add(int a, int b); Task<P> GetAsync(); }
                        """
                    )
                );
                Check.True(!callbackOnly.Contains("protocol"), "no protocol for a callback");
                Check.True(!callbackOnly.Contains("MARK: Errors"), "no error section");
                Check.True(callbackOnly.Contains("enum Host {"), "host enum");
                TypeCheck("callbacks-only", callbackOnly);
                var channelOnly = Render(
                    Analyze(
                        """
                        using System.Threading.Tasks;
                        using DotNative.Plugins;
                        namespace C;
                        [NativeChannel("c.api", Version = 1)] public interface IApi { Task<int> GetAsync(); }
                        """
                    )
                );
                Check.True(!channelOnly.Contains("MARK: Types"), "no types section");
                Check.True(channelOnly.Contains("protocol Api"), "protocol");
                TypeCheck("channel-only", channelOnly);
            }
        );
        run(
            "swift identifiers: keywords are backticked, other names are sanitised",
            () =>
            {
                foreach (
                    var keyword in new[]
                    {
                        "class",
                        "default",
                        "in",
                        "init",
                        "self",
                        "Self",
                        "func",
                        "return",
                        "true",
                        "nil",
                        "Any",
                        "try",
                        "let",
                        "var",
                        "protocol",
                        "inout",
                        "where",
                    }
                )
                    Check.Equal("`" + keyword + "`", SwiftEmitter.Identifier(keyword), keyword);
                foreach (
                    var plain in new[]
                    {
                        "value",
                        "async",
                        "type",
                        "Type",
                        "some",
                        "any",
                        "get",
                        "set",
                        "x1",
                        "_x",
                        "sink",
                    }
                )
                    Check.Equal(plain, SwiftEmitter.Identifier(plain), plain);
                Check.Equal("my_name", SwiftEmitter.Identifier("my-name"));
                Check.Equal("_9lives", SwiftEmitter.Identifier("9lives"));
                Check.Equal("a_b", SwiftEmitter.Identifier("a b"));
                Check.Equal("_empty", SwiftEmitter.Identifier(""));
            }
        );
        run(
            "swift literals: strings are escaped and ASCII-only",
            () =>
            {
                Check.Equal("\"plain\"", SwiftEmitter.StringLiteral("plain"));
                Check.Equal("\"a\\\"b\\\\c\"", SwiftEmitter.StringLiteral("a\"b\\c"));
                Check.Equal("\"\\n\\r\\t\\0\"", SwiftEmitter.StringLiteral("\n\r\t\0"));
                Check.Equal("\"\\u{1}\\u{7F}\"", SwiftEmitter.StringLiteral("\u0001\u007f"));
                Check.Equal(
                    "\"\\u{E9}\\u{1F600}\"",
                    SwiftEmitter.StringLiteral("\u00e9\U0001F600")
                );
                Check.Equal("\"\\u{FFFD}\"", SwiftEmitter.StringLiteral("\ud800"));
                Check.Equal("\"\\\\(x)\"", SwiftEmitter.StringLiteral("\\(x)"));
                Check.Equal(
                    "a\"b\\\n\u0001",
                    SwiftEmitter.UnescapeCSharp("\"a\\\"b\\\\\\n\\u0001\"")
                );
                Check.Equal("\U0001F600", SwiftEmitter.UnescapeCSharp("\"\\U0001F600\""));
            }
        );
        run(
            "swift defaults: every default kind renders",
            () =>
            {
                var set = Analyze(TortureSource).Set;
                var literals = set
                    .Contracts.First(c => c.Name == "torture.all")
                    .Methods.First(m => m.Wire == "literals");
                string Rendered(string wire)
                {
                    var parameter = literals.Parameters.First(p => p.Wire == wire);
                    return SwiftEmitter.DefaultExpression(
                        parameter.Type,
                        parameter.Default!,
                        set.Dtos
                    );
                }
                Check.Equal("5", Rendered("a"));
                Check.Equal("-7", Rendered("b"));
                Check.Equal("4000000000", Rendered("c"));
                Check.Equal("18446744073709551615", Rendered("d"));
                Check.Equal("1.5", Rendered("e"));
                Check.Equal("2.25", Rendered("f"));
                Check.Equal("Decimal(string: \"1.50\")!", Rendered("g"));
                Check.Equal("true", Rendered("h"));
                Check.Equal("\"q\\\"uote\\\\ \\n\\t\\r \\u{1} \\u{E9} \\u{1F600}\"", Rendered("i"));
                Check.Equal("nil", Rendered("j"));
                Check.Equal(".class", Rendered("k").Replace("`", ""));
                Check.Equal(".class", Rendered("k").Replace("`", ""));
                Check.Equal("nil", Rendered("l"));
                Check.Equal("Pair(left: 0, right: 0)", Rendered("m"));
                Check.Equal("nil", Rendered("n"));
                Check.Equal("nil", Rendered("o"));
                Check.Equal("Double.nan", Rendered("p"));
                Check.Equal("-Float.infinity", Rendered("q"));
                Check.Equal("nil", Rendered("r"));
                Check.Equal(
                    "UUID(uuid: (0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0))",
                    Rendered("s")
                );
                Check.Equal("ChannelDateTime(ticks: 0)", Rendered("t"));
                Check.Equal("ChannelDuration(ticks: 0)", Rendered("u"));
                Check.Equal(".`in`", Rendered("w"));
                Check.Equal("nil", Rendered("x"));
                Check.Equal("-128", Rendered("y"));
                Check.Equal("\"\"", Rendered("z"));
            }
        );
    }
}
