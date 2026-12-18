using DotNative.Contracts;

/// <summary>One test per DNCH diagnostic, each driven through the real incremental generator.</summary>
internal static class DiagnosticTests
{
    private const string Header = """
        #nullable enable
        using System;
        using System.Collections.Generic;
        using System.Threading;
        using System.Threading.Tasks;
        using DotNative.Plugins;
        namespace T;
        public record Point(double X, double Y);
        public enum Shade { Light = 0, Dark = 1 }
        [NativeError("t.not_found")] public sealed partial class NotFoundException : NativeChannelException;

        """;

    private static TestCompilation.GeneratorRun Generate(
        string body,
        string? lockText = null,
        bool natives = false
    )
    {
        var sources = new List<(string Name, string Text)>();
        sources.Add(("Contract.cs", Header + body));
        return TestCompilation.Run(TestCompilation.Create(sources, true), lockText, natives);
    }

    private static string[] Ids(string body) => TestCompilation.Ids(Generate(body));

    private static void Expect(string body, params string[] expected)
    {
        var run = Generate(body);
        Check.Sequence(
            expected.OrderBy(i => i, StringComparer.Ordinal),
            TestCompilation.Ids(run).Distinct(),
            "diagnostic ids ("
                + string.Join("; ", run.GeneratorDiagnostics.Select(d => d.GetMessage()))
                + ")"
        );
    }

    private static string Channel(string members, string attributes = "") =>
        $"[NativeChannel(\"t.sample\")]{attributes} public interface ISample {{ {members} }}";

    internal static void Register(Action<string, Action> run)
    {
        run(
            "a valid contract produces no diagnostics",
            () =>
                Expect(
                    Channel(
                        "int Add(int a, int b); Task<Point?> PingAsync(CancellationToken cancellationToken = default);"
                    )
                )
        );

        run("DNCH001 unsupported type: char", () => Expect(Channel("void M(char c);"), "DNCH001"));
        run(
            "DNCH001 unsupported type: DateTime, object, tuple, class, dynamic and generic records",
            () =>
            {
                Expect(Channel("DateTime M();"), "DNCH001");
                Expect(Channel("void M(object o);"), "DNCH001");
                Expect(Channel("void M((int, int) pair);"), "DNCH001");
                Expect(
                    Channel("void M(Plain plain);") + " public class Plain { public int X; }",
                    "DNCH001"
                );
                Expect(
                    Channel("void M(Generic<int> value);") + " public record Generic<T>(T Value);",
                    "DNCH001"
                );
                Expect(Channel("void M(Dictionary<Guid, int> map);"), "DNCH001");
                Expect(Channel("void M(ref int value);"), "DNCH001");
                Expect(
                    Channel("void M(Wrapper wrapper);") + " public record Wrapper(Task Inner);",
                    "DNCH001"
                );
            }
        );
        run(
            "DNCH002 synchronous method with CancellationToken",
            () => Expect(Channel("int M(CancellationToken token);"), "DNCH002")
        );
        run(
            "DNCH003 duplicate wire method names, including overloads and renames",
            () =>
            {
                Expect(Channel("void A(); void A(int x);"), "DNCH003");
                Expect(Channel("Task AAsync(); void A();"), "DNCH003");
                Expect(Channel("[NativeMethod(\"b\")] void A(); void B();"), "DNCH003");
            }
        );
        run(
            "DNCH004 CancellationToken not last or repeated",
            () =>
            {
                Expect(Channel("Task M(CancellationToken token, int x);"), "DNCH004");
                Expect(
                    Channel("Task M(CancellationToken first, CancellationToken second);"),
                    "DNCH004"
                );
            }
        );
        run(
            "DNCH005 [Background] on a synchronous channel method",
            () => Expect(Channel("[Background] int M();"), "DNCH005")
        );
        run(
            "DNCH006 both [MainThread] and [Background]",
            () =>
            {
                Expect(Channel("[MainThread, Background] Task M();"), "DNCH006");
                Expect(Channel("Task M();", " [MainThread, Background]"), "DNCH006");
            }
        );
        run(
            "DNCH007 invalid channel name or version",
            () =>
            {
                Expect(
                    "[NativeChannel(\"bad name\")] public interface IA { void M(); }",
                    "DNCH007"
                );
                Expect("[NativeChannel(\"\")] public interface IA { void M(); }", "DNCH007");
                Expect("[NativeChannel(\"a.b#c\")] public interface IA { void M(); }", "DNCH007");
                Expect(
                    "[NativeChannel(\"a.b\", Version = 0)] public interface IA { void M(); }",
                    "DNCH007"
                );
                Expect("[NativeCallback(\"-a\")] public interface IA { void M(); }", "DNCH007");
            }
        );
        run(
            "DNCH008 generic, property, event or inheriting contract interface",
            () =>
            {
                Expect("[NativeChannel(\"a.b\")] public interface IA<T> { void M(); }", "DNCH008");
                Expect(Channel("int Value { get; }"), "DNCH008");
                Expect(Channel("event Action Changed;"), "DNCH008");
                Expect(
                    "public interface IBase { } [NativeChannel(\"a.b\")] public interface IA : IBase { void M(); }",
                    "DNCH008"
                );
                Expect(Channel("void M<T>();"), "DNCH008");
            }
        );
        run(
            "DNCH009 unsupported default value",
            () =>
            {
                Expect(Channel("void M(Shade shade = (Shade)5);"), "DNCH009");
                Expect(
                    Channel(
                        "void M(Shade shade = Shade.Dark, string text = \"x\", int? n = null, Point p = default, double d = 1.5);"
                    )
                );
            }
        );
        run(
            "DNCH010 duplicate wire member or parameter names",
            () =>
            {
                Expect(
                    Channel("void M([NativeName(\"x\")] int a, [NativeName(\"x\")] int b);"),
                    "DNCH010"
                );
                Expect(
                    Channel("void M(Dup value);")
                        + " public record Dup([property: NativeName(\"x\")] int A, int X);",
                    "DNCH010"
                );
            }
        );
        run(
            "DNCH011 invalid [NativeError] class",
            () =>
            {
                Expect(
                    "[NativeError(\"t.a\")] public sealed class NotPartial : NativeChannelException { public NotPartial() : base(\"t.a\", \"m\") { } }",
                    "DNCH011"
                );
                Expect(
                    "[NativeError(\"t.b\")] public sealed partial class WrongBase : Exception;",
                    "DNCH011"
                );
                Expect(
                    "[NativeError(\"t.not_found\")] public sealed partial class DuplicateCode : NativeChannelException;",
                    "DNCH011"
                );
                Expect(
                    "[NativeError(\"bad code\")] public sealed partial class BadCode : NativeChannelException;",
                    "DNCH011"
                );
            }
        );
        run(
            "DNCH012 [NativeThrows] type without [NativeError]",
            () =>
            {
                Expect(
                    "public class Plain : Exception { } "
                        + Channel("[NativeThrows(typeof(Plain))] void M();"),
                    "DNCH012"
                );
                Expect(Channel("[NativeThrows(typeof(NotFoundException))] void M();"));
            }
        );
        run(
            "DNCH013 stream misuse",
            () =>
            {
                Expect(
                    "[NativeCallback(\"t.host\")] public interface IHost { IAsyncEnumerable<int> WatchAsync(); }",
                    "DNCH013"
                );
                Expect(Channel("Task<IAsyncEnumerable<int>> WatchAsync();"), "DNCH013");
                Expect(
                    Channel(
                        "IAsyncEnumerable<int> WatchAsync(CancellationToken cancellationToken = default);"
                    )
                );
            }
        );
        run(
            "DNCH014 reserved names",
            () =>
            {
                Expect(Channel("[NativeMethod(\"$meta\")] void M();"), "DNCH014");
                Expect(Channel("void M([NativeName(\"$x\")] int a);"), "DNCH014");
                Expect(
                    Channel("void M(Reserved value);")
                        + " public record Reserved([property: NativeName(\"$k\")] int A);",
                    "DNCH014"
                );
                Expect(Channel("void Describe();"));
            }
        );
        run(
            "DNCH015 duplicate channel name and version",
            () =>
            {
                Expect(
                    "[NativeChannel(\"a.b\")] public interface IA { void M(); } [NativeChannel(\"a.b\")] public interface IB { void M(); }",
                    "DNCH015"
                );
                Expect(
                    "[NativeChannel(\"a.b\")] public interface IA { void M(); } [NativeChannel(\"a.b\", Version = 2)] public interface IB { void M(); }"
                );
                Expect(
                    "[NativeChannel(\"a.b\")] public interface IA { void M(); } [NativeCallback(\"a.b\")] public interface IB { void M(); }",
                    "DNCH015"
                );
            }
        );

        // DNCH100: staleness against dotnative/contracts.lock.
        const string Body =
            "[NativeChannel(\"t.sample\")] public interface ISample { int Add(int a, int b); }";
        string MatchingLock()
        {
            var sources = new List<(string Name, string Text)>();
            sources.Add(("Contract.cs", Header + Body));
            var set = ContractAnalysis.Analyze(TestCompilation.Create(sources, true)).Set;
            return ContractLock.Create(set, []).ToText();
        }
        run(
            "DNCH100 missing lock file fails the build",
            () =>
            {
                var run = Generate(Body, null, true);
                Check.Sequence(["DNCH100"], TestCompilation.Ids(run));
                Check.True(
                    run.GeneratorDiagnostics[0]
                        .GetMessage()
                        .Contains("dotnative/contracts.lock is missing"),
                    run.GeneratorDiagnostics[0].GetMessage()
                );
            }
        );
        run(
            "DNCH100 stale lock names the contract and both hashes",
            () =>
            {
                var stale = MatchingLock()
                    .Replace(
                        ContractLock.Parse(MatchingLock()).Contracts[0].Hash,
                        "0123456789abcdef"
                    );
                var run = Generate(Body, stale, true);
                Check.Sequence(["DNCH100"], TestCompilation.Ids(run));
                var message = run.GeneratorDiagnostics[0].GetMessage();
                Check.True(
                    message.StartsWith("Native contract files are stale: t.sample v1 is ")
                        && message.Contains("but dotnative/contracts.lock has 0123456789abcdef.")
                        && message.EndsWith("Run 'dotnative plugin generate'."),
                    message
                );
            }
        );
        run(
            "DNCH100 lock without the contract, or from another generator version",
            () =>
            {
                Check.Sequence(
                    ["DNCH100"],
                    TestCompilation.Ids(Generate(Body, "# x\ngenerator 1\n", true))
                );
                Check.Sequence(
                    ["DNCH100"],
                    TestCompilation.Ids(
                        Generate(Body, MatchingLock().Replace("generator 1", "generator 99"), true)
                    )
                );
            }
        );
        run(
            "DNCH100 matching lock passes",
            () => Check.Sequence([], TestCompilation.Ids(Generate(Body, MatchingLock(), true)))
        );
        run(
            "DNCH100 opt-out with DotNativeContractNatives=false",
            () =>
            {
                Check.Sequence([], TestCompilation.Ids(Generate(Body, null, false)));
                Check.Sequence([], TestCompilation.Ids(Generate(Body, "stale", false)));
            }
        );
        run(
            "DNCH100 lock path matches any directory ending in dotnative/contracts.lock",
            () =>
            {
                Check.True(
                    ContractLock.IsLockPath("/a/b/dotnative/contracts.lock")
                        && ContractLock.IsLockPath("C:\\a\\dotnative\\contracts.lock")
                );
                Check.True(!ContractLock.IsLockPath("/a/contracts.lock"));
            }
        );
        run(
            "DNCH100 is not reported when no contract is declared",
            () =>
                Check.Sequence(
                    [],
                    TestCompilation.Ids(Generate("public record Unused(int A);", null, true))
                )
        );
    }
}
