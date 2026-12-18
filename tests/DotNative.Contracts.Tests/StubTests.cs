using DotNative.Contracts;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using MethodKind = Microsoft.CodeAnalysis.MethodKind;
using TypeKind = Microsoft.CodeAnalysis.TypeKind;

/// <summary>
/// The CLI resolves contract projects against <c>Section7Declarations.stub</c> when DotNative is
/// not referenced. These tests fail when the stub's public signatures drift from the real runtime.
/// </summary>
internal static class StubTests
{
    private static readonly SymbolDisplayFormat Format = new(
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters
            | SymbolDisplayGenericsOptions.IncludeVariance,
        memberOptions: SymbolDisplayMemberOptions.IncludeAccessibility
            | SymbolDisplayMemberOptions.IncludeModifiers
            | SymbolDisplayMemberOptions.IncludeType
            | SymbolDisplayMemberOptions.IncludeParameters
            | SymbolDisplayMemberOptions.IncludeContainingType
            | SymbolDisplayMemberOptions.IncludeExplicitInterface,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType
            | SymbolDisplayParameterOptions.IncludeName
            | SymbolDisplayParameterOptions.IncludeDefaultValue
            | SymbolDisplayParameterOptions.IncludeParamsRefOut,
        propertyStyle: SymbolDisplayPropertyStyle.ShowReadWriteDescriptor,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes
            | SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers
            | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier
    );

    private static string ReadSource(string relative) =>
        File.ReadAllText(Path.Combine(Check.RepositoryRoot, relative));

    private static TestCompilation.GeneratorRun GenerateReference(bool realRuntime)
    {
        var sources = new List<(string Name, string Text)>();
        if (!realRuntime)
        {
            // Without DotNative.dll the stub and the attribute declarations supply the section 7
            // surface; ContractValue is the one generated-code dependency the stub leaves out.
            sources.Add(("Section7Declarations.cs", ContractSources.RuntimeDeclarations));
            sources.Add(("ContractAttributes.cs", ContractSources.Attributes));
            sources.Add(
                ("ContractValue.cs", ReadSource("src/DotNative/Plugins/Contracts/ContractValue.cs"))
            );
        }
        sources.Add(("ReferenceContract.cs", TestCompilation.ReferenceContract));
        var compilation = TestCompilation.Create(
            sources,
            dependencyInjection: true,
            realRuntime: realRuntime
        );
        return TestCompilation.Run(compilation, natives: false);
    }

    private static IEnumerable<string> Describe(ITypeSymbol type)
    {
        var header =
            $"{type.TypeKind} {type.DeclaredAccessibility} {(type.IsSealed ? "sealed " : "")}{(type.IsAbstract && type.TypeKind == TypeKind.Class ? "abstract " : "")}{(type.IsStatic ? "static " : "")}{type.ToDisplayString(Format)} : {type.BaseType?.ToDisplayString(Format)} [{string.Join(", ", type.Interfaces.Select(i => i.ToDisplayString(Format)).OrderBy(n => n, StringComparer.Ordinal))}]";
        yield return header;
        foreach (var member in type.GetMembers())
        {
            if (
                member.DeclaredAccessibility
                is not (Accessibility.Public or Accessibility.Protected)
            )
                continue;
            if (
                member is IMethodSymbol
                {
                    MethodKind: MethodKind.PropertyGet or MethodKind.PropertySet
                }
            )
                continue;
            yield return "  " + member.ToDisplayString(Format);
        }
    }

    private static SortedSet<string> Surface(Compilation compilation, ISet<string>? only = null)
    {
        var result = new SortedSet<string>(StringComparer.Ordinal);
        var assembly = compilation.Assembly;
        void Walk(INamespaceSymbol ns)
        {
            foreach (var type in ns.GetTypeMembers())
                if (
                    type.DeclaredAccessibility == Accessibility.Public
                    && (only is null || only.Contains(type.Name))
                )
                    foreach (var line in Describe(type))
                        result.Add(type.Name + "|" + line);
            foreach (var child in ns.GetNamespaceMembers())
                Walk(child);
        }
        Walk(assembly.GlobalNamespace);
        return result;
    }

    internal static void Register(Action<string, Action> run)
    {
        run(
            "runtime stub: the reference contract generates identical C# against the stub and the real runtime",
            () =>
            {
                var stub = GenerateReference(false);
                var real = GenerateReference(true);
                Check.Sequence([], TestCompilation.Ids(stub), "stub generator diagnostics");
                Check.Sequence([], TestCompilation.Ids(real), "real generator diagnostics");
                Check.Sequence(
                    [],
                    TestCompilation.CompilerProblems(stub.Output).Select(p => p.ToString()),
                    "generated C# against the stub"
                );
                Check.Sequence(
                    [],
                    TestCompilation.CompilerProblems(real.Output).Select(p => p.ToString()),
                    "generated C# against the real runtime"
                );
                Check.Sequence(
                    real.Sources.OrderBy(s => s.HintName, StringComparer.Ordinal)
                        .Select(s => s.HintName + "\n" + s.Text),
                    stub.Sources.OrderBy(s => s.HintName, StringComparer.Ordinal)
                        .Select(s => s.HintName + "\n" + s.Text),
                    "generated sources"
                );
            }
        );

        run(
            "runtime stub: public member signatures match the real DotNative.Plugins types",
            () =>
            {
                var stubCompilation = TestCompilation.Create(
                    [("Section7Declarations.cs", ContractSources.RuntimeDeclarations)],
                    realRuntime: false
                );
                var realCompilation = TestCompilation.Create([], realRuntime: true);
                var names = stubCompilation
                    .Assembly.GlobalNamespace.GetNamespaceMembers()
                    .SelectMany(Flatten)
                    .Where(t => t.DeclaredAccessibility == Accessibility.Public)
                    .Select(t => t.Name)
                    .ToHashSet(StringComparer.Ordinal);
                Check.True(names.Count >= 8, "the stub declares the section 7 types");
                var stubSurface = Surface(stubCompilation);
                var realReference =
                    realCompilation.GetAssemblyOrModuleSymbol(
                        realCompilation
                            .References.OfType<PortableExecutableReference>()
                            .Single(r => Path.GetFileName(r.FilePath) == "DotNative.dll")
                    ) as IAssemblySymbol
                    ?? throw new Exception("DotNative.dll not referenced");
                var realSurface = new SortedSet<string>(StringComparer.Ordinal);
                foreach (var name in names)
                {
                    var type =
                        realReference.GetTypeByMetadataName("DotNative.Plugins." + name)
                        ?? throw new Exception(
                            $"The stub declares DotNative.Plugins.{name}, which the real runtime does not."
                        );
                    foreach (var line in Describe(type))
                        realSurface.Add(type.Name + "|" + line);
                }
                // IPlatformChannels is an opaque handle for generated code; the real interface
                // has members the stub deliberately leaves out.
                var missing = stubSurface.Where(line => !realSurface.Contains(line)).ToList();
                var extra = realSurface
                    .Where(line =>
                        !stubSurface.Contains(line) && !line.StartsWith("IPlatformChannels|")
                    )
                    .ToList();
                Check.Sequence([], missing, "stub signatures missing from the real runtime");
                Check.Sequence([], extra, "real public signatures missing from the stub");
            }
        );
    }

    private static IEnumerable<INamedTypeSymbol> Flatten(INamespaceSymbol ns) =>
        ns.GetTypeMembers().Concat(ns.GetNamespaceMembers().SelectMany(Flatten));
}
