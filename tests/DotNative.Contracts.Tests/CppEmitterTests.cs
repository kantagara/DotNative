using System.Diagnostics;
using DotNative.Contracts;

/// <summary>The C++ emitter: golden equality, a torture contract (snapshot and compile), helpers and errors.</summary>
internal static class CppEmitterTests
{
    private const string TortureSource = """
        #nullable enable
        using System;
        using System.Collections.Generic;
        using System.Threading;
        using System.Threading.Tasks;
        using DotNative.Plugins;

        namespace Acme.Torture
        {
            public enum Color : long { Red = 0, Green = -5, Blue = long.MaxValue }
            public enum Lowest : long { Floor = long.MinValue }
            public enum Big : ulong { Zero = 0, Huge = ulong.MaxValue }
            public enum Tiny : sbyte { Neg = -128, Pos = 127 }
            public enum Word : ushort { A = 1, B = 65535 }
            public enum Flagged : uint { None = 0, All = uint.MaxValue }
            public enum Keyword { Delete = 0, @default = 2, @class = 3, ERROR = 4, min = 5 }

            public readonly record struct Pair(int @int, string @class);
            public sealed record Leaf(string Name, int Max, double Min, int Near, string Delete, string _hidden, string Contract);
            public sealed record Empty();
            public sealed record Node(string Label, IReadOnlyList<Node> Children, Leaf? Leaf, Empty Marker);
            public sealed record Alpha(string Name, List<Beta> Betas, Gamma? Gamma);
            public sealed record Beta(int Id, List<Alpha> Alphas);
            public sealed record Gamma(int Id, Beta? Beta);
            public sealed record Wide(
                bool Flag = true, sbyte I8 = -8, short I16 = -16, int I32 = int.MinValue,
                long I64 = long.MinValue, byte U8 = 200, ushort U16 = 65535, uint U32 = 4000000000U,
                ulong U64 = ulong.MaxValue, float F32 = 1.5f, float F32Nan = float.NaN,
                double F64 = 1e20, double Inf = double.PositiveInfinity, double NegInf = double.NegativeInfinity,
                double Whole = 5, double Tiny = 1e-7, decimal Money = 1.50m,
                string Text = "line\n\"quote\" \\ ? ?? \u00e9 \U0001F600 \u0001 \t",
                string? Maybe = null, string Empty = "", int? Count = 5, int? NoCount = null,
                Color Color = Color.Green, Color? OptionalColor = Color.Blue, Big Big = Big.Huge,
                Guid Id = default, DateTimeOffset When = default, TimeSpan Span = default,
                byte[]? Blob = null, List<int>? Xs = null, Pair Pair = default, Keyword Keyword = Keyword.@default,
                Uri? Link = null, Dictionary<string, int>? Map = null);

            [NativeError("torture.missing")] public sealed partial class MissingException : NativeChannelException;
            [NativeError("torture.denied")] public sealed partial class DeniedException : NativeChannelException;

            [NativeChannel("acme.torture", Version = 3)]
            [NativeThrows(typeof(MissingException))]
            public interface ITorture
            {
                void Idle();
                int Add(int a, int b = 5);
                Wide Echo(Wide value);
                string Keywords(int @int, string @class, bool @new = false, double min = 1.5, int max = 3, int near = 1);
                [NativeMethod("delete")] void Remove([NativeName("Pair")] Pair pair, string _impl = "", string dotnative = "");
                Task NothingAsync();
                Task<List<Node>> TreeAsync(Node root, int depth = 2);
                [Background] Task<Alpha> MutualAsync(Alpha alpha, string tag = "x", string result = "r");
                [MainThread] Task<int> ExplicitAsync(CancellationToken cancellationToken);
                IAsyncEnumerable<Node> WalkAsync(Node root, int limit = 10, CancellationToken cancellationToken = default);
                IAsyncEnumerable<int> TicksAsync(CancellationToken cancellationToken = default);
                Task<Dictionary<long, Dictionary<string, List<int?>>>> NestedAsync(IReadOnlyDictionary<int, Alpha> map, Dictionary<byte, string> small);
                byte[] Blob(ReadOnlyMemory<byte> data, byte[]? maybe = null);
                [NativeThrows(typeof(DeniedException))]
                Task<Gamma?> FindAsync(Guid id, Uri? link = null, DateTimeOffset when = default, TimeSpan span = default, decimal amount = 1.50m);
                Color Paint(Color c = Color.Green, Big big = Big.Huge, Tiny? t = null, Keyword k = Keyword.@default, Lowest low = Lowest.Floor, Word w = Word.B, Flagged f = Flagged.All);
                List<bool> Flags(List<bool> flags);
                Task<IReadOnlyList<string?>> NamesAsync(IEnumerable<string?> names);
            }

            [NativeCallback("acme.torture.host", Version = 1)]
            [Background]
            public interface IHost
            {
                int Add(int a, int b = 1);
                void Notify(string message);
                [MainThread] string Name();
                Task<Alpha> FetchAsync(Alpha seed, string callback = "", CancellationToken cancellationToken = default);
                Task DoneAsync();
                ValueTask<int?> MaybeAsync(int a = 1);
                Node Walk(Node root);
            }
        }

        namespace Acme.Other
        {
            [NativeChannel("acme.other", Version = 1)]
            public interface IOther
            {
                Acme.Torture.Node Echo(Acme.Torture.Node node);
            }
        }
        """;

    private static ContractSet Analyze(string source, bool allowValueCycles = false)
    {
        var sources = new List<(string Name, string Text)>();
        sources.Add(("Source.cs", source));
        var analysis = ContractAnalysis.Analyze(TestCompilation.Create(sources));
        Check.Sequence(
            [],
            analysis
                .Diagnostics.Where(d => !(allowValueCycles && d.Id == "DNCH016"))
                .Select(DotNative.Contracts.ContractDiagnostics.Format),
            "analysis diagnostics"
        );
        return analysis.Set;
    }

    private static string Torture() => CppEmitter.Generate(Analyze(TortureSource));

    private static string Golden =>
        File.ReadAllText(
                Path.Combine(
                    Check.RepositoryRoot,
                    "tests",
                    "native",
                    "contracts",
                    "golden",
                    "Contracts.g.hpp"
                )
            )
            .Replace("\r\n", "\n");

    internal static string? Compiler()
    {
        foreach (var name in new[] { "c++", "clang++", "g++" })
            try
            {
                var info = new ProcessStartInfo(name, "--version")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                using var process = Process.Start(info)!;
                process.StandardOutput.ReadToEnd();
                process.StandardError.ReadToEnd();
                process.WaitForExit();
                if (process.ExitCode == 0)
                    return name;
            }
            catch (System.ComponentModel.Win32Exception) { }
        return null;
    }

    private static string CompileHeader(string compiler, string header)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "dotnative-cpp-tests-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "Contracts.g.hpp"), header);
            File.WriteAllText(
                Path.Combine(directory, "unit.cpp"),
                "#include <Contracts.g.hpp>\nint main() { return 0; }\n"
            );
            var info = new ProcessStartInfo(
                compiler,
                "-std=c++17 -Wall -Wextra -Werror -pthread -fsyntax-only -I \""
                    + Path.Combine(Check.RepositoryRoot, "native", "plugins", "cpp")
                    + "\" -I \""
                    + directory
                    + "\" \""
                    + Path.Combine(directory, "unit.cpp")
                    + "\""
            )
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var process = Process.Start(info)!;
            var errors = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode == 0 ? "" : output + errors.Result;
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static void Throws(string source, string fragment)
    {
        // DNCH016 normally stops generation earlier; the emitter keeps its own check as a backstop.
        var set = Analyze(source, allowValueCycles: true);
        var error = Check.Throws<InvalidOperationException>(() => CppEmitter.Generate(set));
        Check.True(error.Message.Contains(fragment), "Unexpected message: " + error.Message);
    }

    private static string Contract(string types, string members) =>
        "#nullable enable\nusing System;\nusing System.Collections.Generic;\nusing System.Threading.Tasks;\nusing DotNative.Plugins;\nnamespace T;\n"
        + types
        + "\n[NativeChannel(\"t.t\", Version = 1)] public interface ITest {\n"
        + members
        + "\n}\n";

    private static void WithCompiler(Action<string> body)
    {
        var compiler = Compiler();
        if (compiler is null)
        {
            Console.WriteLine("SKIP cpp: no C++ compiler (c++, clang++, g++) on PATH");
            return;
        }
        body(compiler);
    }

    internal static void Register(Action<string, Action> run)
    {
        run(
            "cpp: reference contract equals the committed golden",
            () =>
            {
                var set = SnapshotTests.ReferenceAnalysis().Set;
                Check.Equal(Golden, CppEmitter.Generate(set), "Contracts.g.hpp");
            }
        );
        run(
            "cpp: golden carries the real contract hashes",
            () =>
            {
                var set = SnapshotTests.ReferenceAnalysis().Set;
                foreach (var contract in set.Contracts)
                    Check.True(Golden.Contains(contract.Hash), contract.Hash + " missing");
                Check.True(!Golden.Contains("0000000000000000"), "placeholder hash left");
                Check.True(!Golden.Contains("1111111111111111"), "placeholder hash left");
            }
        );
        run(
            "cpp: Emit writes Windows and Linux files only for existing directories",
            () =>
            {
                var set = SnapshotTests.ReferenceAnalysis().Set;
                var all = new CppEmitter().Emit(
                    set,
                    new NativeEmitContext(
                        "/p",
                        null,
                        d => d is "Platform/Windows" or "Platform/Linux",
                        "Sample"
                    )
                );
                Check.Sequence(
                    [
                        "Platform/Linux/Sample.Contracts.g.hpp",
                        "Platform/Windows/Sample.Contracts.g.hpp",
                    ],
                    all.Select(f => f.RelativePath).OrderBy(p => p, StringComparer.Ordinal),
                    "paths"
                );
                Check.Equal(all[0].Content, all[1].Content, "identical content");
                Check.Equal(
                    0,
                    new CppEmitter()
                        .Emit(set, new NativeEmitContext("/p", null, d => d == "Platform/iOS"))
                        .Count,
                    "no desktop directories"
                );
                Check.Equal(
                    "Platform/Linux/Sample.Contracts.g.hpp",
                    new CppEmitter()
                        .Emit(
                            set,
                            new NativeEmitContext("/p", null, d => d == "Platform/Linux", "Sample")
                        )
                        .Single()
                        .RelativePath
                );
                Check.True(!all[0].Content.Contains('\r'), "LF only");
            }
        );
        run(
            "cpp: torture contract snapshot",
            () => Check.Snapshot("Torture.cpp.g.hpp.txt", Torture())
        );
        run(
            "cpp: torture contract output is deterministic",
            () => Check.Equal(Torture(), Torture(), "two runs")
        );
        run(
            "cpp: torture contract shape (namespace, ordering, defaults, escapes)",
            () =>
            {
                var text = Torture();
                Check.True(text.Contains("namespace Acme {"), "common namespace prefix");
                var beta = text.IndexOf("struct Beta {", StringComparison.Ordinal);
                var gamma = text.IndexOf("struct Gamma {", StringComparison.Ordinal);
                var alpha = text.IndexOf("struct Alpha {", StringComparison.Ordinal);
                Check.True(0 < beta && beta < gamma && gamma < alpha, "strong-edge order");
                Check.True(text.Contains("struct Alpha;"), "forward declaration");
                Check.True(text.Contains("int32_t int_{};"), "int_ member");
                Check.True(text.Contains("std::string class_{};"), "class_ member");
                Check.True(text.Contains("std::numeric_limits<float>::quiet_NaN()"), "float NaN");
                Check.True(text.Contains("(-2147483647 - 1)"), "int min");
                Check.True(text.Contains("(-9223372036854775807LL - 1)"), "long min");
                Check.True(text.Contains("4000000000U"), "uint suffix");
                Check.True(text.Contains("18446744073709551615ULL"), "ulong suffix");
                Check.True(text.Contains("1.5f"), "float suffix");
                Check.True(text.Contains("\\?\\?"), "trigraph guard");
                Check.True(text.Contains("\\303\\251"), "UTF-8 octal escape");
                Check.True(text.Contains("Keyword::default_"), "keyword enumerator");
                Check.True(text.Contains("ERROR_ ="), "macro enumerator");
                Check.True(text.Contains("Huge = -1,"), "ulong enum value");
                Check.True(text.Contains("Floor = (-9223372036854775807LL - 1),"), "long min enum");
                Check.True(
                    text.Contains("HostThread::Any") && text.Contains("HostThread::Main"),
                    "host threads"
                );
                Check.True(text.Contains("virtual void delete_("), "method keyword");
                Check.True(text.Contains("\"delete\""), "wire name stays unescaped");
            }
        );
        run(
            "cpp: torture contract compiles warning-free with the SDK headers",
            () =>
                WithCompiler(compiler =>
                {
                    var problems = CompileHeader(compiler, Torture());
                    Check.True(problems.Length == 0, problems);
                })
        );
        run(
            "cpp: reference golden compiles warning-free with the SDK headers",
            () =>
                WithCompiler(compiler =>
                {
                    var problems = CompileHeader(compiler, Golden);
                    Check.True(problems.Length == 0, problems);
                })
        );
        run(
            "cpp: keyword and macro identifiers get a trailing underscore",
            () =>
            {
                foreach (
                    var name in new[]
                    {
                        "class",
                        "int",
                        "delete",
                        "default",
                        "new",
                        "register",
                        "template",
                        "typename",
                        "union",
                        "xor",
                        "min",
                        "max",
                        "near",
                        "far",
                        "interface",
                        "ERROR",
                        "DELETE",
                        "std",
                        "dotnative",
                        "linux",
                        "final",
                    }
                )
                    Check.Equal(name + "_", CppSyntax.Identifier(name), name);
                foreach (
                    var name in new[] { "value", "name", "Class", "intValue", "u8", "i32", "when" }
                )
                    Check.Equal(name, CppSyntax.Identifier(name), name);
                Check.Equal("u_hidden", CppSyntax.Identifier("_hidden"));
                Check.Equal("a_b", CppSyntax.Identifier("a__b"));
                Check.Equal("n1x", CppSyntax.Identifier("1x"));
                Check.Equal("u00e9", CppSyntax.Identifier("\u00e9"));
                Check.Equal(
                    "point_",
                    CppSyntax.Identifier("point", new HashSet<string> { "point" })
                );
            }
        );
        run(
            "cpp: default literal rendering",
            () =>
            {
                Check.Equal("5.0", CppSyntax.FloatLiteral("5", false));
                Check.Equal("1.5", CppSyntax.FloatLiteral("1.5", false));
                Check.Equal("1E+20", CppSyntax.FloatLiteral("1E+20", false));
                Check.Equal("1E-07f", CppSyntax.FloatLiteral("1E-07", true));
                Check.Equal("-0.0f", CppSyntax.FloatLiteral("-0", true));
                Check.Equal(
                    "std::numeric_limits<double>::quiet_NaN()",
                    CppSyntax.FloatLiteral("NaN", false)
                );
                Check.Equal(
                    "-std::numeric_limits<float>::infinity()",
                    CppSyntax.FloatLiteral("-Infinity", true)
                );
                Check.Throws<InvalidOperationException>(() =>
                    CppSyntax.FloatLiteral("0x1p3", false)
                );
                Check.Equal("-8", CppSyntax.IntegerLiteral(TypeKind.I8, "-8"));
                Check.Equal("7", CppSyntax.IntegerLiteral(TypeKind.I32, "7"));
                Check.Equal(
                    "(-2147483647 - 1)",
                    CppSyntax.IntegerLiteral(TypeKind.I32, "-2147483648")
                );
                Check.Equal("7LL", CppSyntax.IntegerLiteral(TypeKind.I64, "7"));
                Check.Equal(
                    "(-9223372036854775807LL - 1)",
                    CppSyntax.IntegerLiteral(TypeKind.I64, "-9223372036854775808")
                );
                Check.Equal("7U", CppSyntax.IntegerLiteral(TypeKind.U32, "7"));
                Check.Equal("7ULL", CppSyntax.IntegerLiteral(TypeKind.U64, "7"));
                Check.Equal("200", CppSyntax.IntegerLiteral(TypeKind.U8, "200"));
                Check.Equal("-1", CppSyntax.EnumeratorValue(TypeKind.U64, "18446744073709551615"));
                Check.Equal("200", CppSyntax.EnumeratorValue(TypeKind.U8, "200"));
                Check.Equal("4294967295", CppSyntax.EnumeratorValue(TypeKind.U32, "4294967295"));
                Check.Equal("\"\"", CppSyntax.StringLiteral(""));
                Check.Equal("\"a\\\"b\\\\c\\n\\r\\t\"", CppSyntax.StringLiteral("a\"b\\c\n\r\t"));
                Check.Equal("\"\\?\\?=\"", CppSyntax.StringLiteral("??="));
                Check.Equal("\"\\001\\177\"", CppSyntax.StringLiteral("\u0001\u007f"));
                Check.Equal("\"\\303\\251\"", CppSyntax.StringLiteral("\u00e9"));
                Check.Equal("\"\\360\\237\\230\\200\"", CppSyntax.StringLiteral("\U0001F600"));
                Check.Equal("\"\\357\\277\\275\"", CppSyntax.StringLiteral("\ud800"));
                Check.Equal("a\n\"b\"\u0001", CppSyntax.UnquoteCSharp("\"a\\n\\\"b\\\"\\u0001\""));
                Check.Equal("", CppSyntax.UnquoteCSharp("\"\""));
            }
        );
        run(
            "cpp: defaults reach members, decoders and signatures",
            () =>
            {
                var text = Torture();
                Check.True(text.Contains("int32_t i32 = (-2147483647 - 1);"), "member default");
                Check.True(text.Contains("std::optional<int32_t> count = 5;"), "optional default");
                Check.True(
                    text.Contains("std::optional<int32_t> noCount = std::nullopt;"),
                    "null default"
                );
                Check.True(
                    text.Contains("std::string id = \"00000000-0000-0000-0000-000000000000\";"),
                    "guid default"
                );
                Check.True(
                    text.Contains(
                        "dotnative::DateTime when = dotnative::DateTime{-621355968000000000LL, 0};"
                    ),
                    "datetime default"
                );
                Check.True(
                    text.Contains("virtual int32_t add(int32_t a, int32_t b = 5) = 0;"),
                    "sync default argument"
                );
                Check.True(
                    text.Contains(
                        "virtual void tree(const Node &root, int32_t depth, dotnative::Completer<std::vector<Node>> result) = 0;"
                    ),
                    "no defaults before the completer"
                );
                Check.True(text.Contains("_args.ReadOr<int32_t>(\"depth\", 2)"), "decoder default");
                Check.True(
                    text.Contains("inline int32_t add(int32_t a, int32_t b = 1) {"),
                    "host default argument"
                );
            }
        );
        run(
            "cpp: List<byte> is rejected with a clear message",
            () => Throws(Contract("", "List<byte> Bytes(List<byte> data);"), "list of byte")
        );
        run(
            "cpp: a record containing itself through a nullable is rejected",
            () =>
                Throws(
                    Contract(
                        "public sealed record Self(int Id, Self? Next);",
                        "Self Echo(Self value);"
                    ),
                    "contains itself by value"
                )
        );
        run(
            "cpp: records containing each other by value are rejected",
            () =>
                Throws(
                    Contract(
                        "public sealed record A(B? Other); public sealed record B(A? Other);",
                        "A Echo(A value);"
                    ),
                    "contain each other by value"
                )
        );
        run(
            "cpp: self reference through a list is fine, through a dictionary is not",
            () =>
            {
                var list = CppEmitter.Generate(
                    Analyze(
                        Contract(
                            "public sealed record Self(int Id, List<Self> Next);",
                            "Self Echo(Self value);"
                        )
                    )
                );
                Check.True(list.Contains("std::vector<Self> next{};"), "list self reference");
                Throws(
                    Contract(
                        "public sealed record Self(int Id, Dictionary<string, Self> Next);",
                        "Self Echo(Self value);"
                    ),
                    "contains itself by value"
                );
            }
        );
        run(
            "cpp: two contracts with the same C++ name are rejected",
            () =>
                Throws(
                    "#nullable enable\nusing DotNative.Plugins;\n"
                        + "namespace A { [NativeChannel(\"a.x\", Version = 1)] public interface ISample { int Go(); } }\n"
                        + "namespace B { [NativeChannel(\"b.x\", Version = 1)] public interface ISample { int Go(); } }\n",
                    "already uses"
                )
        );
        run(
            "cpp: contracts without a shared namespace use GeneratedContracts",
            () =>
            {
                var text = CppEmitter.Generate(
                    Analyze(
                        "#nullable enable\nusing DotNative.Plugins;\n"
                            + "namespace A.One { [NativeChannel(\"a.x\", Version = 1)] public interface IFirst { int Go(); } }\n"
                            + "namespace B.Two { [NativeChannel(\"b.x\", Version = 1)] public interface ISecond { int Go(); } }\n"
                    )
                );
                Check.True(text.Contains("namespace GeneratedContracts {"), "fallback namespace");
                var set = Analyze(
                    "#nullable enable\nusing DotNative.Plugins;\n"
                        + "namespace A.One { [NativeChannel(\"a.x\", Version = 1)] public interface IFirst { int Go(); } }\n"
                        + "namespace B.Two { [NativeChannel(\"b.x\", Version = 1)] public interface ISecond { int Go(); } }\n"
                );
                Check.True(
                    CppEmitter
                        .Generate(set, "DotNative.My-Plugin")
                        .Contains("namespace GeneratedContracts::DotNative_My_Plugin {"),
                    "plugin-unique fallback namespace"
                );
            }
        );
        run(
            "cpp: callbacks-only and channel-only projects",
            () =>
            {
                var callbacks = CppEmitter.Generate(
                    Analyze(
                        "#nullable enable\nusing DotNative.Plugins;\nnamespace N { [NativeCallback(\"n.host\", Version = 1)] public interface IHost { void Ping(); } }\n"
                    )
                );
                Check.True(
                    !callbacks.Contains("// Types") && !callbacks.Contains("RegisterHost"),
                    "callbacks only"
                );
                Check.True(callbacks.Contains("namespace Host {"), "host namespace");
                var channels = CppEmitter.Generate(
                    Analyze(
                        "#nullable enable\nusing DotNative.Plugins;\nnamespace N { [NativeChannel(\"n.api\", Version = 1)] public interface IApi { void Ping(); } }\n"
                    )
                );
                Check.True(
                    channels.Contains("RegisterApi") && !channels.Contains("HostCall"),
                    "channel only"
                );
                WithCompiler(compiler =>
                {
                    Check.Equal("", CompileHeader(compiler, callbacks), "callbacks only compile");
                    Check.Equal("", CompileHeader(compiler, channels), "channel only compile");
                });
            }
        );
    }
}
