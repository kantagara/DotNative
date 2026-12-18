using DotNative.Contracts;

internal static class SnapshotTests
{
    internal static CSharpCompilationHolder Reference(bool dependencyInjection = true)
    {
        var sources = new List<(string Name, string Text)>();
        sources.Add(("ReferenceContract.cs", TestCompilation.ReferenceContract));
        return new(TestCompilation.Create(sources, dependencyInjection));
    }

    internal sealed record CSharpCompilationHolder(
        Microsoft.CodeAnalysis.CSharp.CSharpCompilation Compilation
    );

    internal static AnalysisResult ReferenceAnalysis() =>
        ContractAnalysis.Analyze(Reference().Compilation);

    internal static void Register(Action<string, Action> run)
    {
        run(
            "reference contract: no analysis diagnostics",
            () =>
            {
                var analysis = ReferenceAnalysis();
                Check.Sequence(
                    [],
                    analysis.Diagnostics.Select(DotNative.Contracts.ContractDiagnostics.Format),
                    "diagnostics"
                );
                Check.Equal(2, analysis.Set.Contracts.Count, "contract count");
                Check.Equal(2, analysis.Errors.Count, "error count");
            }
        );
        run(
            "reference contract: canonical text snapshot",
            () =>
                Check.Snapshot(
                    "ReferenceContract.canonical.txt",
                    ReferenceAnalysis().Set.CanonicalText
                )
        );
        run(
            "reference contract: per-contract text and hash snapshot",
            () =>
            {
                var set = ReferenceAnalysis().Set;
                var text = string.Join(
                    "\n",
                    set.Contracts.Select(c =>
                        $"{c.Name} v{c.Version} {c.Hash}\n---\n{ContractCanonical.ContractText(c)}"
                    )
                );
                Check.Snapshot("ReferenceContract.hashes.txt", text);
            }
        );
        run(
            "reference contract: generated C# snapshot",
            () =>
            {
                var generated = TestCompilation.Run(Reference().Compilation, natives: false);
                Check.Sequence([], TestCompilation.Ids(generated), "generator diagnostics");
                var text = string.Join(
                    "\n",
                    generated
                        .Sources.OrderBy(s => s.HintName, StringComparer.Ordinal)
                        .Select(s => "//// " + s.HintName + "\n" + s.Text)
                );
                Check.Snapshot("ReferenceContract.generated.cs.txt", text);
            }
        );
        run(
            "reference contract: generated C# without Microsoft.Extensions.DependencyInjection has no Add method",
            () =>
            {
                var generated = TestCompilation.Run(Reference(false).Compilation, natives: false);
                var all = string.Concat(generated.Sources.Select(s => s.Text));
                Check.True(!all.Contains("IServiceCollection"), "DI emitted without the reference");
                Check.True(all.Contains("SampleApiRegistration"), "registration class missing");
            }
        );
    }
}
