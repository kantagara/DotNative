using DotNative.Contracts;
using Microsoft.CodeAnalysis;

/// <summary>The generated C# compiles cleanly, and the generated codec behaves.</summary>
internal static class CompileTests
{
    internal static TestCompilation.GeneratorRun GenerateReference(
        bool dependencyInjection,
        string assemblyName = "ContractTests",
        bool harness = false
    )
    {
        var sources = new List<(string Name, string Text)>();
        sources.Add(("ReferenceContract.cs", TestCompilation.ReferenceContract));
        if (harness)
            sources.Add(("CodecHarness.cs", CodecHarness.Source));
        var compilation = TestCompilation.Create(sources, dependencyInjection, assemblyName);
        return TestCompilation.Run(compilation, natives: false);
    }

    internal static void Register(Action<string, Action> run)
    {
        run(
            "an internal contract keeps its generated registration internal",
            () =>
            {
                var sources = new List<(string Name, string Text)>
                {
                    (
                        "Contract.cs",
                        """
                        #nullable enable
                        using System.Threading.Tasks;
                        using DotNative.Plugins;
                        namespace T;
                        internal sealed record Item(long Id);
                        [NativeChannel("t.internal", Version = 1)]
                        internal interface IInternalApi { Task<Item?> GetAsync(long id); }
                        """
                    ),
                };
                var generated = TestCompilation.Run(
                    TestCompilation.Create(sources, true),
                    natives: false
                );
                Check.Sequence([], TestCompilation.Ids(generated), "generator diagnostics");
                var text = string.Concat(generated.Sources.Select(s => s.Text));
                Check.True(
                    text.Contains("internal static class InternalApiRegistration")
                        && !text.Contains("public static class InternalApiRegistration"),
                    "registration of an internal contract is internal"
                );
                Check.Sequence(
                    [],
                    TestCompilation.CompilerProblems(generated.Output).Select(p => p.ToString()),
                    "compiler diagnostics"
                );
            }
        );

        foreach (var di in new[] { true, false })
            run(
                $"generated C# for the reference contract compiles with zero errors and warnings (DI reference: {di})",
                () =>
                {
                    var generated = GenerateReference(di);
                    Check.Sequence([], TestCompilation.Ids(generated), "generator diagnostics");
                    var problems = TestCompilation.CompilerProblems(generated.Output);
                    Check.Sequence([], problems.Select(p => p.ToString()), "compiler diagnostics");
                    Check.Equal(
                        di,
                        generated.Sources.Any(s => s.Text.Contains("AddSampleApi")),
                        "AddSampleApi emitted"
                    );
                }
            );

        run(
            "generated C# compiles with warnings as errors in a nullable-enabled, documented project",
            () =>
            {
                var generated = GenerateReference(true);
                var strict = (
                    (Microsoft.CodeAnalysis.CSharp.CSharpCompilation)generated.Output
                ).WithOptions(
                    new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(
                        OutputKind.DynamicallyLinkedLibrary,
                        nullableContextOptions: NullableContextOptions.Enable,
                        generalDiagnosticOption: ReportDiagnostic.Error
                    )
                );
                var errors = strict
                    .GetDiagnostics()
                    .Where(d => d.Severity == DiagnosticSeverity.Error && !d.Id.StartsWith("DNCH"));
                Check.Sequence([], errors.Select(e => e.ToString()), "diagnostics");
            }
        );

        run(
            "generated codec round-trips the reference DTOs and reports paths for malformed input",
            () =>
            {
                var generated = GenerateReference(true, harness: true);
                Check.Sequence(
                    [],
                    TestCompilation.CompilerProblems(generated.Output).Select(p => p.ToString()),
                    "compiler diagnostics"
                );
                var assembly = TestCompilation.Load(generated.Output);
                var harness =
                    assembly.GetType("CodecHarness") ?? throw new Exception("harness missing");
                var failures = (string)harness.GetMethod("Run")!.Invoke(null, null)!;
                Check.Equal("", failures, "codec harness failures");
            }
        );
    }
}
