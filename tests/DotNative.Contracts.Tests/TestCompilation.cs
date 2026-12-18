using System.Collections.Immutable;
using System.Reflection;
using DotNative.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

/// <summary>Builds in-memory Roslyn compilations of contract sources and runs the generator over them.</summary>
internal static class TestCompilation
{
    internal static string Resource(string name)
    {
        using var stream =
            typeof(TestCompilation).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException("Missing resource " + name);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    internal static string ReferenceContract => Resource("ReferenceContract.cs");

    internal static readonly ImmutableArray<MetadataReference> RuntimeReferences = (
        (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!
    )
        .Split(Path.PathSeparator)
        .Where(path =>
            Path.GetFileName(path) is var file
            && !file.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal)
            && !file.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal)
            && (file == "DotNative.dll" || !file.StartsWith("DotNative", StringComparison.Ordinal))
        )
        .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
        .ToImmutableArray();

    internal static readonly MetadataReference DependencyInjection =
        MetadataReference.CreateFromFile(
            typeof(Microsoft.Extensions.DependencyInjection.IServiceCollection).Assembly.Location
        );

    internal static CSharpCompilation Create(
        IEnumerable<(string Name, string Text)> sources,
        bool dependencyInjection = false,
        string assemblyName = "ContractTests",
        OutputKind kind = OutputKind.DynamicallyLinkedLibrary,
        bool realRuntime = true
    )
    {
        var options = new CSharpParseOptions(LanguageVersion.CSharp12);
        var references = realRuntime
            ? RuntimeReferences
            : RuntimeReferences.RemoveAll(r =>
                r is PortableExecutableReference { FilePath: { } path }
                && Path.GetFileName(path) == "DotNative.dll"
            );
        if (dependencyInjection)
            references = references.Add(DependencyInjection);
        return CSharpCompilation.Create(
            assemblyName,
            sources.Select(s => CSharpSyntaxTree.ParseText(s.Text, options, s.Name)),
            references,
            new CSharpCompilationOptions(
                kind,
                nullableContextOptions: NullableContextOptions.Enable
            )
        );
    }

    internal sealed class Config(Dictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, out string value) =>
            values.TryGetValue(key, out value!);
    }

    internal sealed class Options(Dictionary<string, string> global) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new Config(global);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) =>
            new Config(new Dictionary<string, string>());

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) =>
            new Config(new Dictionary<string, string>());
    }

    internal sealed class LockText(string path, string text) : AdditionalText
    {
        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default) =>
            SourceText.From(text);
    }

    internal sealed record GeneratorRun(
        Compilation Output,
        IReadOnlyList<Diagnostic> GeneratorDiagnostics,
        IReadOnlyList<(string HintName, string Text)> Sources
    );

    /// <summary>
    /// Runs the incremental generator. <paramref name="lockText"/> null means no lock file is passed;
    /// <paramref name="natives"/> false sets DotNativeContractNatives=false.
    /// </summary>
    internal static GeneratorRun Run(
        Compilation compilation,
        string? lockText = null,
        bool natives = true
    )
    {
        var global = new Dictionary<string, string>();
        if (!natives)
            global[ContractGenerator.NativesProperty] = "false";
        var additional = lockText is null
            ? ImmutableArray<AdditionalText>.Empty
            : ImmutableArray.Create<AdditionalText>(
                new LockText("/p/dotnative/contracts.lock", lockText)
            );
        var driver = CSharpGeneratorDriver.Create(
            [new ContractGenerator().AsSourceGenerator()],
            additional,
            (CSharpParseOptions)compilation.SyntaxTrees.First().Options,
            new Options(global)
        );
        driver = (CSharpGeneratorDriver)
            driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        var result = driver.GetRunResult();
        var sources = result
            .Results.SelectMany(r => r.GeneratedSources)
            .Select(s => (s.HintName, s.SourceText.ToString()))
            .ToList();
        return new GeneratorRun(output, result.Diagnostics, sources);
    }

    internal static string[] Ids(GeneratorRun run) =>
        run
            .GeneratorDiagnostics.Select(d => d.Id)
            .OrderBy(i => i, StringComparer.Ordinal)
            .ToArray();

    /// <summary>Compiler errors and warnings (not generator diagnostics) of the output compilation.</summary>
    internal static IReadOnlyList<Diagnostic> CompilerProblems(Compilation compilation) =>
        compilation
            .GetDiagnostics()
            .Where(d => d.Severity >= DiagnosticSeverity.Warning && !d.Id.StartsWith("DNCH"))
            .ToList();

    internal static Assembly Load(Compilation compilation)
    {
        using var stream = new MemoryStream();
        var emit = compilation.Emit(stream);
        if (!emit.Success)
            throw new InvalidOperationException(
                "Emit failed: "
                    + string.Join(
                        "\n",
                        emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
                    )
            );
        return Assembly.Load(stream.ToArray());
    }
}
