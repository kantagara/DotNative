using System.Globalization;
using DotNative.Contracts;

/// <summary>The contract hash covers wire-visible facts only, and is stable otherwise.</summary>
internal static class HashTests
{
    private const string Header = """
        #nullable enable
        using System;
        using System.Collections.Generic;
        using System.Threading;
        using System.Threading.Tasks;
        using DotNative.Plugins;
        namespace T;

        """;

    private const string Types = """
        public record Point(double X, double Y);
        public enum Shade { Light = 0, Dark = 1 }
        public record Box(Point Corner, Shade Shade);
        [NativeError("t.not_found")] public sealed partial class NotFoundException : NativeChannelException;
        """;

    private const string Contract = """
        [NativeChannel("t.sample", Version = 1)]
        public interface ISample
        {
            int Add(int a, int b);
            Task<Box> BoxAsync(Point corner, Shade shade = Shade.Dark, CancellationToken cancellationToken = default);
        }
        """;

    private static string HashOf(string source, string name = "t.sample")
    {
        var sources = new List<(string Name, string Text)>();
        sources.Add(("Contract.cs", Header + source));
        var analysis = ContractAnalysis.Analyze(TestCompilation.Create(sources, true));
        Check.Sequence([], analysis.Diagnostics.Select(ContractDiagnostics.Format), "diagnostics");
        var hash = (
            analysis.Set.Contracts.Count == 1
                ? analysis.Set.Contracts[0]
                : analysis.Set.Contracts.Single(c => c.Name == name)
        ).Hash;
        Check.True(
            hash.Length == 16 && hash.All(c => "0123456789abcdef".Contains(c)),
            "hash is 16 lowercase hex characters: " + hash
        );
        return hash;
    }

    private static readonly string Baseline = HashOf(Types + Contract);

    private static void Differs(string label, string source) =>
        Check.True(HashOf(source) != Baseline, label + " must change the hash");

    internal static void Register(Action<string, Action> run)
    {
        run(
            "a record whose only primary-constructor parameter is its own type keeps its member",
            () =>
            {
                var sources = new List<(string Name, string Text)>
                {
                    (
                        "Contract.cs",
                        Header
                            + """
                            public record Chain(Chain? Next);
                            public sealed record Link(string Name, Link? Next);
                            [NativeChannel("t.chain", Version = 1)]
                            public interface IChain { Task<Chain?> GetAsync(Link link); }
                            """
                    ),
                };
                var analysis = ContractAnalysis.Analyze(TestCompilation.Create(sources, true));
                // The by-value cycles are DNCH016 errors; the model is still produced for the check.
                Check.Sequence(
                    ["DNCH016", "DNCH016"],
                    analysis.Diagnostics.Select(d => d.Id),
                    "diagnostics"
                );
                var dtos = analysis.Set.Contracts.Single().Dtos;
                var chain = dtos.Single(d => d.Name == "Chain");
                Check.Equal("Next", string.Join(",", chain.Members.Select(m => m.Name)));
                Check.Equal("next", chain.Members.Single().Wire);
                var link = dtos.Single(d => d.Name == "Link");
                Check.Equal("Name,Next", string.Join(",", link.Members.Select(m => m.Name)));
            }
        );
        run(
            "hash is stable under reordering unrelated types, comments, whitespace and unrelated contracts",
            () =>
            {
                Check.Equal(Baseline, HashOf(Types + Contract));
                var reordered = """
                    [NativeError("t.not_found")] public sealed partial class NotFoundException : NativeChannelException;
                    public record Box(Point Corner, Shade Shade);
                    public enum Shade { Light = 0, Dark = 1 }
                    /// <summary>Docs and comments are not part of the contract.</summary>
                    public record Point(double X, double Y);
                    public record Unrelated(string Other, int[] Numbers);
                    public enum UnrelatedEnum { A, B }
                    [NativeChannel("t.other")] public interface IOther { Unrelated Get(UnrelatedEnum e); }
                    """;
                Check.Equal(
                    Baseline,
                    HashOf(
                        reordered
                            + "\n\n"
                            + Contract.Replace("int Add", "// comment\n    int   Add")
                    )
                );
            }
        );
        run(
            "hash is stable under C# parameter-type aliases that map to the same wire type",
            () =>
            {
                Check.Equal(
                    Baseline,
                    HashOf(
                        Types + Contract.Replace("Task<Box> BoxAsync", "ValueTask<Box> BoxAsync")
                    )
                );
            }
        );
        run(
            "hash is culture invariant",
            () =>
            {
                var previous = CultureInfo.CurrentCulture;
                try
                {
                    foreach (var name in new[] { "tr-TR", "de-DE", "ar-SA" })
                    {
                        CultureInfo.CurrentCulture = new CultureInfo(name);
                        Check.Equal(Baseline, HashOf(Types + Contract));
                        Check.Equal(
                            HashOf(
                                Types
                                    + Contract.Replace(
                                        "int Add(int a, int b);",
                                        "int Add(int a, int b, double c = 1.5, decimal d = 2.50m);"
                                    )
                            ),
                            HashOf(
                                Types
                                    + Contract.Replace(
                                        "int Add(int a, int b);",
                                        "int Add(int a, int b, double c = 1.5, decimal d = 2.50m);"
                                    )
                            )
                        );
                    }
                    CultureInfo.CurrentCulture = new CultureInfo("de-DE");
                    var german = HashOf(
                        Types
                            + Contract.Replace(
                                "int Add(int a, int b);",
                                "int Add(int a, int b, double c = 1.5);"
                            )
                    );
                    CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
                    Check.Equal(
                        german,
                        HashOf(
                            Types
                                + Contract.Replace(
                                    "int Add(int a, int b);",
                                    "int Add(int a, int b, double c = 1.5);"
                                )
                        )
                    );
                }
                finally
                {
                    CultureInfo.CurrentCulture = previous;
                }
            }
        );
        run(
            "hash changes with a parameter type",
            () =>
                Differs(
                    "parameter type",
                    Types
                        + Contract
                            .Replace("int Add(int a, int b)", "long Add(int a, int b)")
                            .Replace("int a, int b", "long a, int b")
                )
        );
        run(
            "hash changes with a default value",
            () =>
                Differs(
                    "default",
                    Types
                        + Contract.Replace("Shade shade = Shade.Dark", "Shade shade = Shade.Light")
                )
        );
        run(
            "hash changes when a default is added or removed",
            () =>
                Differs(
                    "added default",
                    Types + Contract.Replace("int Add(int a, int b)", "int Add(int a, int b = 3)")
                )
        );
        run(
            "hash changes with a thread attribute",
            () =>
            {
                Differs(
                    "[Background]",
                    Types
                        + Contract.Replace("Task<Box> BoxAsync", "[Background] Task<Box> BoxAsync")
                );
                Check.Equal(
                    HashOf(
                        Types
                            + Contract.Replace(
                                "Task<Box> BoxAsync",
                                "[Background] Task<Box> BoxAsync"
                            )
                    ),
                    HashOf(
                        Types
                            + Contract
                                .Replace(
                                    "[NativeChannel(\"t.sample\", Version = 1)]",
                                    "[NativeChannel(\"t.sample\", Version = 1), Background]"
                                )
                                .Replace("int Add(int a, int b);", "int Add(int a, int b);")
                    ),
                    "interface-level and method-level [Background] agree for the async method only when the sync method is unaffected"
                );
            }
        );
        run(
            "hash changes with names, versions, cancellation, errors and method order",
            () =>
            {
                Differs(
                    "wire name",
                    Types + Contract.Replace("int Add", "[NativeMethod(\"plus\")] int Add")
                );
                Differs(
                    "parameter wire name",
                    Types + Contract.Replace("int a, int b", "[NativeName(\"x\")] int a, int b")
                );
                Differs("version", Types + Contract.Replace("Version = 1", "Version = 2"));
                Differs("channel name", Types + Contract.Replace("t.sample", "t.sample2"));
                Differs(
                    "cancellation",
                    Types + Contract.Replace(", CancellationToken cancellationToken = default", "")
                );
                Differs(
                    "declared errors",
                    Types
                        + Contract.Replace(
                            "int Add",
                            "[NativeThrows(typeof(NotFoundException))] int Add"
                        )
                );
                Differs(
                    "method order",
                    Types
                        + Contract
                            .Replace("int Add(int a, int b);", "")
                            .Replace("}", "int Add(int a, int b); }")
                );
                Differs("direction", Types + Contract.Replace("NativeChannel(", "NativeCallback("));
            }
        );
        run(
            "hash changes with a referenced DTO or enum, but not an unreferenced one",
            () =>
            {
                Differs(
                    "record member type",
                    Types.Replace("Point(double X, double Y)", "Point(double X, float Y)")
                        + Contract
                );
                Differs(
                    "record member added",
                    Types.Replace(
                        "Point(double X, double Y)",
                        "Point(double X, double Y, double Z)"
                    ) + Contract
                );
                Differs("enum member value", Types.Replace("Dark = 1", "Dark = 2") + Contract);
                Differs(
                    "enum member added",
                    Types.Replace("Dark = 1", "Dark = 1, Auto = 2") + Contract
                );
                Check.Equal(
                    Baseline,
                    HashOf(Types + " public record Elsewhere(Point P, int Q); " + Contract)
                );
            }
        );
        run(
            "a callback contract hashes its own block only",
            () =>
            {
                var callback =
                    "[NativeCallback(\"t.host\")] public interface IHost { int Add(int a, int b); }";
                var first = HashOf(Types + Contract + callback, "t.host");
                Check.Equal(
                    first,
                    HashOf(
                        Types
                            + Contract.Replace("int Add(int a, int b);", "int Sub(int a, int b);")
                            + callback,
                        "t.host"
                    )
                );
            }
        );
    }
}
