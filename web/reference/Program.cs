using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

var refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
    .Split(Path.PathSeparator)
    .Select(p => MetadataReference.CreateFromFile(p));
var compilation = CSharpCompilation.Create("Reference", references: refs);
var assembly = compilation.SourceModule.ReferencedAssemblySymbols.Single(a =>
    a.Name == "DotNative"
);
IEnumerable<INamedTypeSymbol> Exported(INamespaceOrTypeSymbol root)
{
    foreach (var item in root.GetMembers())
    {
        if (item is INamespaceSymbol ns)
            foreach (var t in Exported(ns))
                yield return t;
        if (item is INamedTypeSymbol { DeclaredAccessibility: Accessibility.Public } type)
        {
            yield return type;
            foreach (var t in Exported(type))
                yield return t;
        }
    }
}
var format = new SymbolDisplayFormat(
    propertyStyle: SymbolDisplayPropertyStyle.ShowReadWriteDescriptor,
    typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
    genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
    miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes
)
    .WithMemberOptions(
        SymbolDisplayMemberOptions.IncludeType
            | SymbolDisplayMemberOptions.IncludeModifiers
            | SymbolDisplayMemberOptions.IncludeParameters
            | SymbolDisplayMemberOptions.IncludeConstantValue
    )
    .WithParameterOptions(
        SymbolDisplayParameterOptions.IncludeParamsRefOut
            | SymbolDisplayParameterOptions.IncludeType
            | SymbolDisplayParameterOptions.IncludeName
            | SymbolDisplayParameterOptions.IncludeDefaultValue
            | SymbolDisplayParameterOptions.IncludeExtensionThis
    )
    .AddMiscellaneousOptions(
        SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier
    );
var types = Exported(assembly.GlobalNamespace)
    .OrderBy(t => t.ToDisplayString(format), StringComparer.Ordinal)
    .Select(t => new
    {
        name = t.ToDisplayString(format),
        ns = t.ContainingNamespace.ToDisplayString(),
        kind = t.TypeKind.ToString(),
        parent = t.BaseType?.ToDisplayString(format),
        interfaces = t
            .Interfaces.Where(i => i.DeclaredAccessibility == Accessibility.Public)
            .Select(i => i.ToDisplayString(format)),
        members = t.GetMembers()
            .Where(m =>
                m.DeclaredAccessibility
                    is Accessibility.Public
                        or Accessibility.Protected
                        or Accessibility.ProtectedOrInternal
            )
            .Where(m =>
                m
                    is IPropertySymbol
                        or IEventSymbol
                        or IFieldSymbol
                        or IMethodSymbol
                        {
                            MethodKind: MethodKind.Constructor
                                or MethodKind.Ordinary
                                or MethodKind.UserDefinedOperator
                                or MethodKind.Conversion
                                or MethodKind.DelegateInvoke
                        }
            )
            .Where(m => t.TypeKind != TypeKind.Enum || m is IFieldSymbol)
            .Where(m => m.Name != "<Clone>$" && m.Name != "value__")
            .Select(m =>
                (m.DeclaredAccessibility == Accessibility.Public ? "" : "protected ")
                + m.ToDisplayString(format)
            ),
    });
File.WriteAllText(args[0], JsonSerializer.Serialize(types));
