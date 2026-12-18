using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace DotNative.Contracts
{
    /// <summary>The DNCH diagnostics of design sections 8 and 10.</summary>
    public static class ContractDiagnostics
    {
        public const string Category = "DotNative.Contracts";

        private static DiagnosticDescriptor Error(string id, string title) =>
            new(id, title, "{0}", Category, DiagnosticSeverity.Error, true);

        public static readonly DiagnosticDescriptor UnsupportedType = Error(
            "DNCH001",
            "Unsupported contract type"
        );
        public static readonly DiagnosticDescriptor SyncCancellation = Error(
            "DNCH002",
            "Synchronous method with CancellationToken"
        );
        public static readonly DiagnosticDescriptor DuplicateMethod = Error(
            "DNCH003",
            "Duplicate wire method name"
        );
        public static readonly DiagnosticDescriptor TokenPosition = Error(
            "DNCH004",
            "CancellationToken must be the last parameter, once"
        );
        public static readonly DiagnosticDescriptor BackgroundSync = Error(
            "DNCH005",
            "[Background] on a synchronous channel method"
        );
        public static readonly DiagnosticDescriptor ConflictingThreads = Error(
            "DNCH006",
            "Both [MainThread] and [Background]"
        );
        public static readonly DiagnosticDescriptor InvalidName = Error(
            "DNCH007",
            "Invalid channel name or version"
        );
        public static readonly DiagnosticDescriptor InvalidInterface = Error(
            "DNCH008",
            "Invalid contract interface"
        );
        public static readonly DiagnosticDescriptor UnsupportedDefault = Error(
            "DNCH009",
            "Unsupported default value"
        );
        public static readonly DiagnosticDescriptor DuplicateMember = Error(
            "DNCH010",
            "Duplicate wire member name"
        );
        public static readonly DiagnosticDescriptor InvalidError = Error(
            "DNCH011",
            "Invalid [NativeError] declaration"
        );
        public static readonly DiagnosticDescriptor InvalidThrows = Error(
            "DNCH012",
            "[NativeThrows] type without [NativeError]"
        );
        public static readonly DiagnosticDescriptor InvalidStream = Error(
            "DNCH013",
            "Invalid stream method"
        );
        public static readonly DiagnosticDescriptor ReservedName = Error(
            "DNCH014",
            "Reserved name"
        );
        public static readonly DiagnosticDescriptor DuplicateChannel = Error(
            "DNCH015",
            "Duplicate channel name and version"
        );
        public static readonly DiagnosticDescriptor RecursiveRecord = Error(
            "DNCH016",
            "Record contains itself by value"
        );
        public static readonly DiagnosticDescriptor StaleNatives = Error(
            "DNCH100",
            "Native contract files are stale"
        );

        public static readonly IReadOnlyList<DiagnosticDescriptor> All = new[]
        {
            UnsupportedType,
            SyncCancellation,
            DuplicateMethod,
            TokenPosition,
            BackgroundSync,
            ConflictingThreads,
            InvalidName,
            InvalidInterface,
            UnsupportedDefault,
            DuplicateMember,
            InvalidError,
            InvalidThrows,
            InvalidStream,
            ReservedName,
            DuplicateChannel,
            RecursiveRecord,
            StaleNatives,
        };

        public static DiagnosticDescriptor Descriptor(string id) => All.First(d => d.Id == id);

        public static Diagnostic ToDiagnostic(DiagnosticInfo info)
        {
            var location = info.Location is { } source
                ? Location.Create(source.Path, source.Span, source.LineSpan)
                : Location.None;
            return Diagnostic.Create(Descriptor(info.Id), location, info.Message);
        }

        internal static DiagnosticInfo Create(string id, string message, Location? location) =>
            new(id, message, Convert(location));

        public static SourceLocationInfo? Convert(Location? location)
        {
            if (location is null || location.Kind != LocationKind.SourceFile)
                return null;
            return new SourceLocationInfo(
                location.SourceTree?.FilePath ?? "",
                location.SourceSpan,
                location.GetLineSpan().Span
            );
        }

        /// <summary>The compiler-style line for command-line output.</summary>
        public static string Format(DiagnosticInfo info)
        {
            var where = info.Location is { } l
                ? l.Path
                    + "("
                    + (l.LineSpan.Start.Line + 1)
                    + ","
                    + (l.LineSpan.Start.Character + 1)
                    + "): "
                : "";
            return where + "error " + info.Id + ": " + info.Message;
        }
    }
}
