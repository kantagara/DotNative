using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis.Text;

namespace DotNative.Contracts
{
    /// <summary>Version of the generator and of the canonical text it produces. Part of every hash.</summary>
    public static class ContractGeneratorInfo
    {
        public const int Version = 1;
    }

    public enum ContractDirection
    {
        /// <summary>[NativeChannel]: C# calls native.</summary>
        Channel,

        /// <summary>[NativeCallback]: native calls C#.</summary>
        Callback,
    }

    public enum TypeKind
    {
        Bool,
        I8,
        I16,
        I32,
        I64,
        U8,
        U16,
        U32,
        U64,
        F32,
        F64,
        Decimal,
        String,
        Bytes,
        DateTime,
        Duration,
        Guid,
        Uri,
        Enum,
        Record,
        List,
        Map,
        Nullable,
    }

    /// <summary>The C# shape of a list, map or byte-string type, needed to emit conversions.</summary>
    public enum CollectionShape
    {
        None,
        Array,
        List,
        IList,
        IReadOnlyList,
        IReadOnlyCollection,
        IEnumerable,
        Dictionary,
        IDictionary,
        IReadOnlyDictionary,
        ReadOnlyMemory,
    }

    /// <summary>
    /// A contract type. <see cref="Clr"/> is the fully qualified C# spelling as declared, including
    /// nullable annotations. Enums and records refer to a <see cref="DtoModel"/> by <see cref="Name"/>.
    /// </summary>
    public sealed record TypeRef(
        TypeKind Kind,
        string Clr,
        string? Name = null,
        TypeRef? Element = null,
        TypeRef? Key = null,
        CollectionShape Shape = CollectionShape.None,
        bool IsValueType = false
    )
    {
        public bool IsInteger =>
            Kind
                is TypeKind.I8
                    or TypeKind.I16
                    or TypeKind.I32
                    or TypeKind.I64
                    or TypeKind.U8
                    or TypeKind.U16
                    or TypeKind.U32
                    or TypeKind.U64;
    }

    public enum DtoKind
    {
        Record,
        Enum,
    }

    public sealed record EnumMember(string Name, string Value);

    /// <summary>A default value as canonical text and as a C# expression.</summary>
    public sealed record DefaultValue(string Text, string Code);

    /// <summary>
    /// A record member (primary-constructor parameter). <see cref="Name"/> is the C# parameter name,
    /// <see cref="Property"/> the property that exposes it, <see cref="Wire"/> the wire key.
    /// </summary>
    public sealed record RecordMember(
        string Name,
        string Property,
        string Wire,
        TypeRef Type,
        DefaultValue? Default
    );

    public sealed record DtoModel(
        DtoKind Kind,
        string Name,
        string Clr,
        bool IsStruct,
        TypeKind Underlying,
        EquatableArray<EnumMember> EnumMembers,
        EquatableArray<RecordMember> Members
    );

    public sealed record ErrorModel(string Code, string Name, string Clr, string Namespace);

    public sealed record ParameterModel(
        string Name,
        string Wire,
        TypeRef Type,
        DefaultValue? Default
    );

    public enum MethodKind
    {
        Sync,
        Async,
        Stream,
    }

    public enum ThreadKind
    {
        Main,
        Background,
    }

    public enum ReturnShape
    {
        Void,
        Value,
        Task,
        TaskOfValue,
        ValueTask,
        ValueTaskOfValue,
        Stream,
    }

    public sealed record MethodModel(
        string Name,
        string Wire,
        MethodKind Kind,
        ThreadKind Thread,
        ReturnShape Shape,
        string ReturnClr,
        TypeRef? Result,
        EquatableArray<ParameterModel> Parameters,
        string? CancellationName,
        EquatableArray<string> Throws
    )
    {
        public bool HasCancellation => CancellationName is not null;
    }

    public sealed record SourceLocationInfo(string Path, TextSpan Span, LinePositionSpan LineSpan);

    public sealed record DiagnosticInfo(string Id, string Message, SourceLocationInfo? Location);

    /// <summary>One [NativeChannel] or [NativeCallback] interface, fully resolved.</summary>
    public sealed record ContractModel(
        ContractDirection Direction,
        string Name,
        uint Version,
        string InterfaceName,
        string Clr,
        string Namespace,
        string BaseName,
        bool IsPublic,
        EquatableArray<MethodModel> Methods,
        EquatableArray<DtoModel> Dtos,
        EquatableArray<ErrorModel> Errors,
        string Hash,
        SourceLocationInfo? Location
    );

    public sealed record ContractParse(
        ContractModel? Model,
        EquatableArray<DiagnosticInfo> Diagnostics
    );

    public sealed record ErrorParse(
        ErrorModel? Model,
        EquatableArray<DiagnosticInfo> Diagnostics,
        SourceLocationInfo? Location
    );

    /// <summary>All contracts of one compilation with the DTOs and errors they reference.</summary>
    public sealed class ContractSet
    {
        public ContractSet(
            IReadOnlyList<ContractModel> contracts,
            IReadOnlyList<DtoModel> dtos,
            IReadOnlyList<ErrorModel> errors
        )
        {
            Contracts = contracts;
            Dtos = dtos;
            Errors = errors;
        }

        /// <summary>Sorted by name, then version.</summary>
        public IReadOnlyList<ContractModel> Contracts { get; }

        /// <summary>Union of the referenced DTOs, sorted by wire type name.</summary>
        public IReadOnlyList<DtoModel> Dtos { get; }

        /// <summary>Union of the declared errors, sorted by code.</summary>
        public IReadOnlyList<ErrorModel> Errors { get; }

        public string CanonicalText => ContractCanonical.Text(this);

        public static ContractSet Create(IEnumerable<ContractModel> contracts)
        {
            var sorted = contracts
                .OrderBy(c => c.Name, StringComparer.Ordinal)
                .ThenBy(c => c.Version)
                .ThenBy(c => c.Direction)
                .ToList();
            var dtos = new Dictionary<string, DtoModel>(StringComparer.Ordinal);
            var errors = new Dictionary<string, ErrorModel>(StringComparer.Ordinal);
            foreach (var contract in sorted)
            {
                foreach (var dto in contract.Dtos)
                    if (!dtos.ContainsKey(dto.Name))
                        dtos.Add(dto.Name, dto);
                foreach (var error in contract.Errors)
                    if (!errors.ContainsKey(error.Code))
                        errors.Add(error.Code, error);
            }
            return new ContractSet(
                sorted,
                dtos.Values.OrderBy(d => d.Name, StringComparer.Ordinal).ToList(),
                errors.Values.OrderBy(e => e.Code, StringComparer.Ordinal).ToList()
            );
        }
    }
}
