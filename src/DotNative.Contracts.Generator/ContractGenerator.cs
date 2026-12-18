using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace DotNative.Contracts
{
    /// <summary>
    /// Incremental generator for typed plugin contracts: C# clients, DI registration, callback
    /// dispatchers, codecs and typed error constructors, plus the native-staleness check (DNCH100).
    /// </summary>
    [Generator(LanguageNames.CSharp)]
    public sealed class ContractGenerator : IIncrementalGenerator
    {
        /// <summary>MSBuild property that opts a project out of the native staleness check.</summary>
        public const string NativesProperty = "build_property.DotNativeContractNatives";

        private sealed record Environment(string AssemblyName, bool DependencyInjection);

        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var channels = context.SyntaxProvider.ForAttributeWithMetadataName(
                ContractNames.NativeChannel,
                static (node, _) => node is InterfaceDeclarationSyntax,
                static (syntax, _) =>
                    ContractParser.ParseInterface(
                        (INamedTypeSymbol)syntax.TargetSymbol,
                        ContractDirection.Channel
                    )
            );
            var callbacks = context.SyntaxProvider.ForAttributeWithMetadataName(
                ContractNames.NativeCallback,
                static (node, _) => node is InterfaceDeclarationSyntax,
                static (syntax, _) =>
                    ContractParser.ParseInterface(
                        (INamedTypeSymbol)syntax.TargetSymbol,
                        ContractDirection.Callback
                    )
            );
            var errors = context.SyntaxProvider.ForAttributeWithMetadataName(
                ContractNames.NativeError,
                static (node, _) => node is TypeDeclarationSyntax,
                static (syntax, _) =>
                    ContractParser.ParseError((INamedTypeSymbol)syntax.TargetSymbol)
            );
            var lockFile = context
                .AdditionalTextsProvider.Where(static text => ContractLock.IsLockPath(text.Path))
                .Select(
                    static (text, cancellation) =>
                        ContractLock.Parse(text.GetText(cancellation)?.ToString() ?? "")
                )
                .Collect();
            var natives = context.AnalyzerConfigOptionsProvider.Select(
                static (options, _) =>
                    !(
                        options.GlobalOptions.TryGetValue(NativesProperty, out var value)
                        && string.Equals(value.Trim(), "false", StringComparison.OrdinalIgnoreCase)
                    )
            );
            var environment = context.CompilationProvider.Select(
                static (compilation, _) =>
                    new Environment(
                        compilation.AssemblyName ?? "Plugin",
                        compilation.GetTypeByMetadataName(
                            "Microsoft.Extensions.DependencyInjection.IServiceCollection"
                        )
                            is not null
                            && compilation.GetTypeByMetadataName(
                                "Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions"
                            )
                                is not null
                    )
            );

            var input = channels
                .Collect()
                .Combine(callbacks.Collect())
                .Combine(errors.Collect())
                .Combine(lockFile)
                .Combine(natives)
                .Combine(environment);
            context.RegisterSourceOutput(
                input,
                static (output, source) =>
                    Execute(
                        output,
                        source.Left.Left.Left.Left.Left,
                        source.Left.Left.Left.Left.Right,
                        source.Left.Left.Left.Right,
                        source.Left.Left.Right,
                        source.Left.Right,
                        source.Right
                    )
            );
        }

        private static void Execute(
            SourceProductionContext output,
            ImmutableArray<ContractParse> channels,
            ImmutableArray<ContractParse> callbacks,
            ImmutableArray<ErrorParse> errors,
            ImmutableArray<ContractLock> lockFiles,
            bool natives,
            Environment environment
        )
        {
            var analysis = ContractAnalysis.Analyze(channels.Concat(callbacks), errors);
            foreach (var diagnostic in analysis.Diagnostics)
                output.ReportDiagnostic(ContractDiagnostics.ToDiagnostic(diagnostic));

            if (natives && analysis.Set.Contracts.Count > 0)
            {
                var lockFile = lockFiles.IsDefaultOrEmpty ? null : lockFiles[0];
                foreach (var diagnostic in ContractLock.Check(analysis.Set.Contracts, lockFile))
                    output.ReportDiagnostic(ContractDiagnostics.ToDiagnostic(diagnostic));
            }

            foreach (
                var emitted in CSharpEmitter.Emit(
                    analysis,
                    environment.AssemblyName,
                    environment.DependencyInjection
                )
            )
                output.AddSource(
                    emitted.HintName,
                    SourceText.From(emitted.Text, System.Text.Encoding.UTF8)
                );
        }
    }
}
