using System.Collections.Immutable;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace DotNative.Contracts;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ComponentStateAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor RecreatedChild = new(
        "DNUI001",
        "Keep stateful children across builds",
        "Creating '{0}' in Build resets its State<T> on each rebuild. Keep the child in a field or lift its state to the parent.",
        "DotNative.State",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true
    );

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(RecreatedChild);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            var component = start.Compilation.GetTypeByMetadataName("DotNative.Component");
            var state = start.Compilation.GetTypeByMetadataName("DotNative.State`1");
            if (component is null || state is null)
                return;

            start.RegisterOperationBlockStartAction(block =>
            {
                if (
                    block.OwningSymbol
                    is not IMethodSymbol { Name: "Build", IsOverride: true } method
                )
                    return;
                while (method.OverriddenMethod is { } parent)
                    method = parent;
                if (!SymbolEqualityComparer.Default.Equals(method.ContainingType, component))
                    return;

                block.RegisterOperationAction(
                    operation =>
                    {
                        var creation = (IObjectCreationOperation)operation.Operation;
                        if (creation.Type is not INamedTypeSymbol type || !IsChild(type, component))
                            return;
                        if (HasSeparateLifetime(creation))
                            return;
                        if (OwnsState(type, state, operation.CancellationToken))
                            operation.ReportDiagnostic(
                                Diagnostic.Create(
                                    RecreatedChild,
                                    creation.Syntax.GetLocation(),
                                    type.Name
                                )
                            );
                    },
                    OperationKind.ObjectCreation
                );
            });
        });
    }

    // A deferred factory or a cached instance outlives a single Build call. A cache is
    // a member or element that is only assigned behind a condition, such as
    // `if (child is null) child = new Child();`. An unconditional assignment still
    // replaces the child on every build.
    private static bool HasSeparateLifetime(IOperation creation)
    {
        bool stored = false;
        for (var parent = creation.Parent; parent != null; parent = parent.Parent)
            switch (parent)
            {
                case IAnonymousFunctionOperation:
                case ILocalFunctionOperation:
                case ICoalesceAssignmentOperation:
                    return true;
                case ISimpleAssignmentOperation assignment:
                    stored |= IsRetainedTarget(assignment.Target);
                    break;
                case IConditionalOperation when stored:
                case ICoalesceOperation when stored:
                    return true;
            }
        return false;
    }

    private static bool IsRetainedTarget(IOperation target) =>
        target switch
        {
            // An object initializer writes to an object that Build is creating.
            IMemberReferenceOperation member => member.Instance
                is not IInstanceReferenceOperation
                {
                    ReferenceKind: InstanceReferenceKind.ImplicitReceiver
                },
            IArrayElementReferenceOperation => true,
            _ => false,
        };

    private static bool IsChild(INamedTypeSymbol type, INamedTypeSymbol component)
    {
        for (var parent = type.BaseType; parent != null; parent = parent.BaseType)
            if (SymbolEqualityComparer.Default.Equals(parent, component))
                return true;
        return false;
    }

    private static bool OwnsState(
        INamedTypeSymbol type,
        INamedTypeSymbol state,
        CancellationToken token
    )
    {
        // Limit the warning to directly initialized state. A child can legitimately
        // receive a long-lived State<T> from its parent through the constructor.
        for (INamedTypeSymbol? current = type; current != null; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                if (member.IsStatic || member.IsImplicitlyDeclared)
                    continue;
                var memberType = member switch
                {
                    IFieldSymbol field => field.Type,
                    IPropertySymbol property => property.Type,
                    _ => null,
                };
                if (!SymbolEqualityComparer.Default.Equals(memberType?.OriginalDefinition, state))
                    continue;
                foreach (var declaration in member.DeclaringSyntaxReferences)
                {
                    var initializer = declaration.GetSyntax(token) switch
                    {
                        VariableDeclaratorSyntax field => field.Initializer,
                        PropertyDeclarationSyntax property => property.Initializer,
                        _ => null,
                    };
                    if (initializer?.Value is BaseObjectCreationExpressionSyntax)
                        return true;
                }
            }
        }
        return false;
    }
}
