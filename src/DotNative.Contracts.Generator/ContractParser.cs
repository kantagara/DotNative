using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DotNative.Contracts
{
    /// <summary>Metadata names of the contract attributes and runtime types the parser recognises.</summary>
    public static class ContractNames
    {
        public const string Namespace = "DotNative.Plugins";
        public const string NativeChannel = "DotNative.Plugins.NativeChannelAttribute";
        public const string NativeCallback = "DotNative.Plugins.NativeCallbackAttribute";
        public const string NativeMethod = "DotNative.Plugins.NativeMethodAttribute";
        public const string NativeName = "DotNative.Plugins.NativeNameAttribute";
        public const string MainThread = "DotNative.Plugins.MainThreadAttribute";
        public const string Background = "DotNative.Plugins.BackgroundAttribute";
        public const string NativeError = "DotNative.Plugins.NativeErrorAttribute";
        public const string NativeThrows = "DotNative.Plugins.NativeThrowsAttribute";
        public const string NativeChannelException = "DotNative.Plugins.NativeChannelException";
    }

    /// <summary>Builds contract models from Roslyn symbols. Shared by the source generator and the CLI.</summary>
    public static class ContractParser
    {
        internal static readonly SymbolDisplayFormat ClrFormat =
            SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
                SymbolDisplayMiscellaneousOptions.UseSpecialTypes
                    | SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers
                    | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier
            );

        /// <summary>Finds every contract interface and [NativeError] class declared in the compilation's own sources.</summary>
        public static (
            IReadOnlyList<INamedTypeSymbol> Interfaces,
            IReadOnlyList<INamedTypeSymbol> Errors
        ) Discover(Compilation compilation)
        {
            var interfaces = new List<INamedTypeSymbol>();
            var errors = new List<INamedTypeSymbol>();
            void Visit(INamespaceOrTypeSymbol container)
            {
                foreach (var member in container.GetMembers())
                {
                    if (member is INamespaceSymbol ns)
                        Visit(ns);
                    else if (member is INamedTypeSymbol type)
                    {
                        if (
                            type.TypeKind == Microsoft.CodeAnalysis.TypeKind.Interface
                            && ContractDirectionOf(type) is not null
                        )
                            interfaces.Add(type);
                        if (HasAttribute(type, ContractNames.NativeError))
                            errors.Add(type);
                        Visit(type);
                    }
                }
            }
            Visit(compilation.Assembly.GlobalNamespace);
            return (interfaces, errors);
        }

        /// <summary>Parses everything <see cref="Discover"/> finds.</summary>
        public static (
            IReadOnlyList<ContractParse> Contracts,
            IReadOnlyList<ErrorParse> Errors
        ) ParseAll(Compilation compilation)
        {
            var (interfaces, errors) = Discover(compilation);
            return (
                interfaces.Select(i => ParseInterface(i, ContractDirectionOf(i)!.Value)).ToList(),
                errors.Select(ParseError).ToList()
            );
        }

        internal static ContractDirection? ContractDirectionOf(INamedTypeSymbol type)
        {
            if (HasAttribute(type, ContractNames.NativeChannel))
                return ContractDirection.Channel;
            if (HasAttribute(type, ContractNames.NativeCallback))
                return ContractDirection.Callback;
            return null;
        }

        internal static bool HasAttribute(ISymbol symbol, string name) =>
            symbol.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == name);

        internal static AttributeData? Attribute(ISymbol symbol, string name) =>
            symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == name);

        internal static string Escape(string identifier) =>
            SyntaxFacts.GetKeywordKind(identifier) != SyntaxKind.None
                ? "@" + identifier
                : identifier;

        public static ContractParse ParseInterface(
            INamedTypeSymbol symbol,
            ContractDirection direction
        ) => new Session().ParseInterface(symbol, direction);

        public static ErrorParse ParseError(INamedTypeSymbol symbol)
        {
            var diagnostics = new List<DiagnosticInfo>();
            var location = symbol.Locations.FirstOrDefault();
            void Report(string message) =>
                diagnostics.Add(ContractDiagnostics.Create("DNCH011", message, location));
            var attribute = Attribute(symbol, ContractNames.NativeError)!;
            var code =
                attribute.ConstructorArguments.Length == 1
                    ? attribute.ConstructorArguments[0].Value as string
                    : null;
            if (!IsValidName(code))
                Report(
                    "[NativeError] code '"
                        + code
                        + "' is not valid; use letters, digits, '.', '-' and '_'."
                );
            if (symbol.TypeKind != Microsoft.CodeAnalysis.TypeKind.Class)
                Report(
                    "'" + symbol.Name + "' must be a class deriving from NativeChannelException."
                );
            if (symbol.IsGenericType)
                Report("'" + symbol.Name + "' must not be generic.");
            if (symbol.ContainingType is not null)
                Report("'" + symbol.Name + "' must be a top-level class.");
            if (
                !symbol.DeclaringSyntaxReferences.Any(r =>
                    r.GetSyntax() is TypeDeclarationSyntax declaration
                    && declaration.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword))
                )
            )
                Report(
                    "'"
                        + symbol.Name
                        + "' must be declared 'partial' so the generator can add its constructors."
                );
            var derives = false;
            for (var type = symbol.BaseType; type is not null; type = type.BaseType)
                if (type.ToDisplayString() == ContractNames.NativeChannelException)
                    derives = true;
            if (!derives)
                Report(
                    "'"
                        + symbol.Name
                        + "' must derive from DotNative.Plugins.NativeChannelException."
                );
            var model =
                diagnostics.Count == 0
                    ? new ErrorModel(
                        code!,
                        symbol.Name,
                        symbol.ToDisplayString(ClrFormat),
                        symbol.ContainingNamespace.IsGlobalNamespace
                            ? ""
                            : symbol.ContainingNamespace.ToDisplayString()
                    )
                    : null;
            return new ErrorParse(
                model,
                diagnostics.ToEquatable(),
                ContractDiagnostics.Convert(location)
            );
        }

        /// <summary>Letters, digits, '.', '-' and '_'; no leading or trailing separator; at most 128 characters.</summary>
        internal static bool IsValidName(string? name)
        {
            if (string.IsNullOrEmpty(name) || name!.Length > 128)
                return false;
            foreach (var c in name)
                if (
                    !(
                        (c >= 'a' && c <= 'z')
                        || (c >= 'A' && c <= 'Z')
                        || (c >= '0' && c <= '9')
                        || c is '.' or '-' or '_'
                    )
                )
                    return false;
            return char.IsLetterOrDigit(name[0]) && char.IsLetterOrDigit(name[name.Length - 1]);
        }

        internal static string LowerFirst(string name) =>
            name.Length == 0 ? name : char.ToLowerInvariant(name[0]).ToString() + name.Substring(1);

        internal static string MethodWireName(string name) =>
            LowerFirst(
                name.Length > 5 && name.EndsWith("Async", StringComparison.Ordinal)
                    ? name.Substring(0, name.Length - 5)
                    : name
            );

        /// <summary>One parse of one contract; collects diagnostics and the DTO closure.</summary>
        private sealed class Session
        {
            private readonly List<DiagnosticInfo> _diagnostics = new();
            private readonly Dictionary<string, string> _claimed = new(StringComparer.Ordinal);
            private readonly Dictionary<string, DtoModel> _dtos = new(StringComparer.Ordinal);
            private readonly Dictionary<string, ErrorModel> _errors = new(StringComparer.Ordinal);
            private Location? _fallback;

            private void Report(string id, string message, Location? location) =>
                _diagnostics.Add(ContractDiagnostics.Create(id, message, location ?? _fallback));

            public ContractParse ParseInterface(
                INamedTypeSymbol symbol,
                ContractDirection direction
            )
            {
                _fallback = symbol.Locations.FirstOrDefault();
                var interfaceLocation = _fallback;
                var channelAttribute = Attribute(symbol, ContractNames.NativeChannel);
                var callbackAttribute = Attribute(symbol, ContractNames.NativeCallback);
                var attribute =
                    direction == ContractDirection.Channel ? channelAttribute : callbackAttribute;
                if (channelAttribute is not null && callbackAttribute is not null)
                    Report(
                        "DNCH008",
                        "'"
                            + symbol.Name
                            + "' cannot be both [NativeChannel] and [NativeCallback].",
                        interfaceLocation
                    );

                var name =
                    attribute?.ConstructorArguments.Length == 1
                        ? attribute.ConstructorArguments[0].Value as string
                        : null;
                uint version = 1;
                var versionValid = true;
                if (attribute is not null)
                    foreach (var named in attribute.NamedArguments)
                        if (named.Key == "Version")
                        {
                            if (named.Value.Value is uint v && v > 0)
                                version = v;
                            else
                                versionValid = false;
                        }
                if (!IsValidName(name))
                    Report(
                        "DNCH007",
                        "Contract name '"
                            + name
                            + "' is not valid; use letters, digits, '.', '-' and '_' (for example 'vendor.maps').",
                        interfaceLocation
                    );
                if (!versionValid)
                    Report(
                        "DNCH007",
                        "Contract version must be a positive integer.",
                        interfaceLocation
                    );

                if (symbol.IsGenericType)
                    Report(
                        "DNCH008",
                        "Contract interface '" + symbol.Name + "' must not be generic.",
                        interfaceLocation
                    );
                if (symbol.Interfaces.Length > 0)
                    Report(
                        "DNCH008",
                        "Contract interface '"
                            + symbol.Name
                            + "' must not inherit another interface.",
                        interfaceLocation
                    );

                var interfaceThread = ReadThread(
                    symbol,
                    interfaceLocation,
                    "'" + symbol.Name + "'"
                );
                var interfaceThrows = ReadThrows(symbol, interfaceLocation);

                var methods = new List<MethodModel>();
                var wireNames = new HashSet<string>(StringComparer.Ordinal);
                foreach (var member in symbol.GetMembers())
                {
                    var memberLocation = member.Locations.FirstOrDefault();
                    switch (member)
                    {
                        case IPropertySymbol property when !property.IsStatic:
                            Report(
                                "DNCH008",
                                "Contract interface members must be methods; '"
                                    + property.Name
                                    + "' is a property.",
                                memberLocation
                            );
                            break;
                        case IEventSymbol evt when !evt.IsStatic:
                            Report(
                                "DNCH008",
                                "Contract interface members must be methods; '"
                                    + evt.Name
                                    + "' is an event.",
                                memberLocation
                            );
                            break;
                        case IMethodSymbol
                        {
                            MethodKind: Microsoft.CodeAnalysis.MethodKind.Ordinary,
                            IsStatic: false
                        } method:
                            var parsed = ParseMethod(
                                method,
                                direction,
                                interfaceThread,
                                interfaceThrows
                            );
                            if (parsed is null)
                                break;
                            if (!wireNames.Add(parsed.Wire))
                                Report(
                                    "DNCH003",
                                    "Method '"
                                        + method.Name
                                        + "' has the wire name '"
                                        + parsed.Wire
                                        + "', which another method already uses (overloads are not supported). Use [NativeMethod] to rename one.",
                                    memberLocation
                                );
                            methods.Add(parsed);
                            break;
                    }
                }

                if (_diagnostics.Count > 0)
                    return new ContractParse(null, _diagnostics.ToEquatable());

                var baseName =
                    symbol.Name.Length > 1 && symbol.Name[0] == 'I' && char.IsUpper(symbol.Name[1])
                        ? symbol.Name.Substring(1)
                        : symbol.Name;
                var model = new ContractModel(
                    direction,
                    name!,
                    version,
                    symbol.Name,
                    symbol.ToDisplayString(ClrFormat),
                    symbol.ContainingNamespace.IsGlobalNamespace
                        ? ""
                        : symbol.ContainingNamespace.ToDisplayString(),
                    baseName,
                    IsEffectivelyPublic(symbol),
                    methods.ToEquatable(),
                    _dtos.Values.OrderBy(d => d.Name, StringComparer.Ordinal).ToEquatable(),
                    _errors.Values.OrderBy(e => e.Code, StringComparer.Ordinal).ToEquatable(),
                    "",
                    ContractDiagnostics.Convert(interfaceLocation)
                );
                return new ContractParse(
                    model with
                    {
                        Hash = ContractCanonical.Hash(model),
                    },
                    EquatableArray<DiagnosticInfo>.Empty
                );
            }

            private static bool IsEffectivelyPublic(INamedTypeSymbol symbol)
            {
                for (INamedTypeSymbol? type = symbol; type is not null; type = type.ContainingType)
                    if (type.DeclaredAccessibility != Accessibility.Public)
                        return false;
                return true;
            }

            /// <summary>Returns the explicit thread of a target, reporting DNCH006 when both attributes are present.</summary>
            private ThreadKind? ReadThread(ISymbol symbol, Location? location, string what)
            {
                var main = HasAttribute(symbol, ContractNames.MainThread);
                var background = HasAttribute(symbol, ContractNames.Background);
                if (main && background)
                    Report("DNCH006", what + " has both [MainThread] and [Background].", location);
                return background ? ThreadKind.Background
                    : main ? ThreadKind.Main
                    : null;
            }

            private List<string> ReadThrows(ISymbol symbol, Location? location)
            {
                var codes = new List<string>();
                foreach (var attribute in symbol.GetAttributes())
                {
                    if (attribute.AttributeClass?.ToDisplayString() != ContractNames.NativeThrows)
                        continue;
                    if (
                        attribute.ConstructorArguments.Length != 1
                        || attribute.ConstructorArguments[0].Value is not INamedTypeSymbol type
                    )
                    {
                        Report(
                            "DNCH012",
                            "[NativeThrows] needs typeof(<an exception class>).",
                            location
                        );
                        continue;
                    }
                    if (!HasAttribute(type, ContractNames.NativeError))
                    {
                        Report(
                            "DNCH012",
                            "'"
                                + type.Name
                                + "' is used in [NativeThrows] but has no [NativeError] attribute.",
                            location
                        );
                        continue;
                    }
                    var parsed = ParseError(type);
                    if (parsed.Model is null)
                    {
                        foreach (var d in parsed.Diagnostics)
                            _diagnostics.Add(d);
                        continue;
                    }
                    _errors[parsed.Model.Code] = parsed.Model;
                    codes.Add(parsed.Model.Code);
                }
                return codes;
            }

            private static bool IsToken(ITypeSymbol type) =>
                type.ToDisplayString() == "System.Threading.CancellationToken";

            private MethodModel? ParseMethod(
                IMethodSymbol method,
                ContractDirection direction,
                ThreadKind? interfaceThread,
                List<string> interfaceThrows
            )
            {
                var location = method.Locations.FirstOrDefault();
                var what = "Method '" + method.Name + "'";
                var before = _diagnostics.Count;

                if (method.IsGenericMethod)
                    Report("DNCH008", what + " must not be generic.", location);

                var wire = MethodWireName(method.Name);
                if (Attribute(method, ContractNames.NativeMethod) is { } nameAttribute)
                    wire =
                        nameAttribute.ConstructorArguments.Length == 1
                            ? nameAttribute.ConstructorArguments[0].Value as string ?? ""
                            : "";
                if (!CheckWireName(wire, what, location))
                    wire = method.Name;

                // Return shape.
                MethodKind kind;
                ReturnShape shape;
                TypeRef? result = null;
                var returnType = method.ReturnType;
                var returnDefinition = (
                    returnType as INamedTypeSymbol
                )?.OriginalDefinition.ToDisplayString();
                if (method.ReturnsVoid)
                {
                    kind = MethodKind.Sync;
                    shape = ReturnShape.Void;
                }
                else if (returnDefinition == "System.Threading.Tasks.Task")
                {
                    kind = MethodKind.Async;
                    shape = ReturnShape.Task;
                }
                else if (returnDefinition == "System.Threading.Tasks.ValueTask")
                {
                    kind = MethodKind.Async;
                    shape = ReturnShape.ValueTask;
                }
                else if (
                    returnDefinition
                    is "System.Threading.Tasks.Task<TResult>"
                        or "System.Threading.Tasks.ValueTask<TResult>"
                )
                {
                    kind = MethodKind.Async;
                    shape =
                        returnDefinition == "System.Threading.Tasks.Task<TResult>"
                            ? ReturnShape.TaskOfValue
                            : ReturnShape.ValueTaskOfValue;
                    var inner = ((INamedTypeSymbol)returnType).TypeArguments[0];
                    if (IsAsyncEnumerable(inner))
                    {
                        Report(
                            "DNCH013",
                            what + " must return IAsyncEnumerable<T> directly, not inside a task.",
                            location
                        );
                        result = null;
                    }
                    else
                        result = MapType(inner, location, what + " result");
                }
                else if (returnDefinition == "System.Collections.Generic.IAsyncEnumerable<T>")
                {
                    kind = MethodKind.Stream;
                    shape = ReturnShape.Stream;
                    if (direction == ContractDirection.Callback)
                        Report(
                            "DNCH013",
                            what
                                + " returns a stream; streams are only allowed in [NativeChannel] interfaces.",
                            location
                        );
                    result = MapType(
                        ((INamedTypeSymbol)returnType).TypeArguments[0],
                        location,
                        what + " stream element"
                    );
                }
                else
                {
                    kind = MethodKind.Sync;
                    shape = ReturnShape.Value;
                    result = MapType(returnType, location, what + " result");
                }

                // Parameters.
                var parameters = new List<ParameterModel>();
                string? cancellationName = null;
                var tokenCount = method.Parameters.Count(p => IsToken(p.Type));
                var wireParameters = new HashSet<string>(StringComparer.Ordinal);
                for (var i = 0; i < method.Parameters.Length; i++)
                {
                    var parameter = method.Parameters[i];
                    var parameterLocation = parameter.Locations.FirstOrDefault() ?? location;
                    var parameterWhat = what + " parameter '" + parameter.Name + "'";
                    if (parameter.RefKind != RefKind.None)
                    {
                        Report(
                            "DNCH001",
                            parameterWhat
                                + " is passed by reference; ref, out and in parameters are not supported.",
                            parameterLocation
                        );
                        continue;
                    }
                    if (IsToken(parameter.Type))
                    {
                        if (tokenCount > 1 || i != method.Parameters.Length - 1)
                            Report(
                                "DNCH004",
                                what
                                    + ": a CancellationToken must be the last parameter and appear once.",
                                parameterLocation
                            );
                        else
                            cancellationName = parameter.Name;
                        continue;
                    }
                    var type = MapType(parameter.Type, parameterLocation, parameterWhat);
                    var parameterWire = ParameterWire(parameter, parameter.Name);
                    if (!CheckWireName(parameterWire, parameterWhat, parameterLocation))
                        parameterWire = parameter.Name;
                    if (!wireParameters.Add(parameterWire))
                        Report(
                            "DNCH010",
                            what
                                + " has two parameters with the wire name '"
                                + parameterWire
                                + "'. Use [NativeName] to rename one.",
                            parameterLocation
                        );
                    DefaultValue? defaultValue = null;
                    if (type is not null && parameter.HasExplicitDefaultValue)
                        defaultValue = DefaultFor(
                            type,
                            parameter.ExplicitDefaultValue,
                            parameterLocation,
                            parameterWhat
                        );
                    if (type is not null)
                        parameters.Add(
                            new ParameterModel(parameter.Name, parameterWire, type, defaultValue)
                        );
                }
                if (kind == MethodKind.Sync && method.Parameters.Any(p => IsToken(p.Type)))
                    Report(
                        "DNCH002",
                        what
                            + " is synchronous and cannot take a CancellationToken. Return a Task to make it cancellable.",
                        location
                    );

                // Threading.
                var methodThread = ReadThread(method, location, what);
                var thread = methodThread ?? interfaceThread ?? ThreadKind.Main;
                if (direction == ContractDirection.Channel && kind == MethodKind.Sync)
                {
                    if (methodThread == ThreadKind.Background)
                        Report(
                            "DNCH005",
                            what
                                + " is a synchronous channel method; [Background] is only allowed on asynchronous methods.",
                            location
                        );
                    thread = ThreadKind.Main;
                }

                // Errors.
                var throws = new List<string>(interfaceThrows);
                throws.AddRange(ReadThrows(method, location));
                var distinct = throws
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(c => c, StringComparer.Ordinal)
                    .ToList();

                if (_diagnostics.Count > before)
                    return null;
                return new MethodModel(
                    method.Name,
                    wire,
                    kind,
                    thread,
                    shape,
                    returnType.ToDisplayString(ClrFormat),
                    result,
                    parameters.ToEquatable(),
                    cancellationName,
                    distinct.ToEquatable()
                );
            }

            private static bool IsAsyncEnumerable(ITypeSymbol type) =>
                (type as INamedTypeSymbol)?.OriginalDefinition.ToDisplayString()
                == "System.Collections.Generic.IAsyncEnumerable<T>";

            private bool CheckWireName(string wire, string what, Location? location)
            {
                if (wire.Length == 0)
                {
                    Report("DNCH014", what + " has an empty wire name.", location);
                    return false;
                }
                if (wire[0] == '$')
                {
                    Report(
                        "DNCH014",
                        what
                            + " uses the reserved wire name '"
                            + wire
                            + "'; names starting with '$' are reserved.",
                        location
                    );
                    return false;
                }
                return true;
            }

            private static string ParameterWire(ISymbol symbol, string csharpName)
            {
                if (
                    Attribute(symbol, ContractNames.NativeName) is
                    { ConstructorArguments.Length: 1 } attribute
                )
                    return attribute.ConstructorArguments[0].Value as string ?? "";
                return LowerFirst(csharpName);
            }

            // ---- types --------------------------------------------------------------------------

            private TypeRef? MapType(ITypeSymbol type, Location? location, string what)
            {
                if (
                    type is INamedTypeSymbol
                    {
                        OriginalDefinition.SpecialType: SpecialType.System_Nullable_T
                    } nullable
                )
                {
                    var inner = MapType(nullable.TypeArguments[0], location, what);
                    return inner is null
                        ? null
                        : new TypeRef(
                            TypeKind.Nullable,
                            type.ToDisplayString(ClrFormat),
                            Element: inner,
                            IsValueType: true
                        );
                }
                if (type.IsReferenceType && type.NullableAnnotation == NullableAnnotation.Annotated)
                {
                    var inner = MapCore(
                        type.WithNullableAnnotation(NullableAnnotation.NotAnnotated),
                        location,
                        what
                    );
                    return inner is null
                        ? null
                        : new TypeRef(
                            TypeKind.Nullable,
                            type.ToDisplayString(ClrFormat),
                            Element: inner
                        );
                }
                return MapCore(type, location, what);
            }

            private TypeRef? Unsupported(
                ITypeSymbol type,
                Location? location,
                string what,
                string reason
            )
            {
                Report(
                    "DNCH001",
                    what
                        + ": type '"
                        + type.ToDisplayString()
                        + "' is not supported in a contract ("
                        + reason
                        + ").",
                    location
                );
                return null;
            }

            private TypeRef? MapCore(ITypeSymbol type, Location? location, string what)
            {
                var clr = type.ToDisplayString(ClrFormat);
                TypeRef Simple(TypeKind kind) => new(kind, clr, IsValueType: type.IsValueType);
                switch (type.SpecialType)
                {
                    case SpecialType.System_Boolean:
                        return Simple(TypeKind.Bool);
                    case SpecialType.System_SByte:
                        return Simple(TypeKind.I8);
                    case SpecialType.System_Int16:
                        return Simple(TypeKind.I16);
                    case SpecialType.System_Int32:
                        return Simple(TypeKind.I32);
                    case SpecialType.System_Int64:
                        return Simple(TypeKind.I64);
                    case SpecialType.System_Byte:
                        return Simple(TypeKind.U8);
                    case SpecialType.System_UInt16:
                        return Simple(TypeKind.U16);
                    case SpecialType.System_UInt32:
                        return Simple(TypeKind.U32);
                    case SpecialType.System_UInt64:
                        return Simple(TypeKind.U64);
                    case SpecialType.System_Single:
                        return Simple(TypeKind.F32);
                    case SpecialType.System_Double:
                        return Simple(TypeKind.F64);
                    case SpecialType.System_Decimal:
                        return Simple(TypeKind.Decimal);
                    case SpecialType.System_String:
                        return Simple(TypeKind.String);
                    case SpecialType.System_Char:
                        return Unsupported(type, location, what, "use string, or an integer type");
                    case SpecialType.System_DateTime:
                        return Unsupported(type, location, what, "use DateTimeOffset");
                    case SpecialType.System_Object:
                        return Unsupported(type, location, what, "declare a record instead");
                }
                if (type is IArrayTypeSymbol array)
                {
                    if (array.Rank != 1)
                        return Unsupported(
                            type,
                            location,
                            what,
                            "only one-dimensional arrays are supported"
                        );
                    if (array.ElementType.SpecialType == SpecialType.System_Byte)
                        return new TypeRef(TypeKind.Bytes, clr, Shape: CollectionShape.Array);
                    var element = MapType(array.ElementType, location, what);
                    return element is null
                        ? null
                        : new TypeRef(
                            TypeKind.List,
                            clr,
                            Element: element,
                            Shape: CollectionShape.Array
                        );
                }
                if (type is not INamedTypeSymbol named)
                    return Unsupported(type, location, what, "not a plain type");
                if (named.TypeKind == Microsoft.CodeAnalysis.TypeKind.Enum)
                    return MapEnum(named, clr, location, what);
                if (named.TypeKind is Microsoft.CodeAnalysis.TypeKind.Delegate)
                    return Unsupported(type, location, what, "delegates are not supported");
                var definition = named.OriginalDefinition.ToDisplayString();
                switch (definition)
                {
                    case "System.DateTimeOffset":
                        return Simple(TypeKind.DateTime);
                    case "System.TimeSpan":
                        return Simple(TypeKind.Duration);
                    case "System.Guid":
                        return Simple(TypeKind.Guid);
                    case "System.Uri":
                        return Simple(TypeKind.Uri);
                    case "System.ReadOnlyMemory<T>":
                        return named.TypeArguments[0].SpecialType == SpecialType.System_Byte
                            ? new TypeRef(
                                TypeKind.Bytes,
                                clr,
                                Shape: CollectionShape.ReadOnlyMemory,
                                IsValueType: true
                            )
                            : Unsupported(
                                type,
                                location,
                                what,
                                "only ReadOnlyMemory<byte> is supported"
                            );
                    case "System.Collections.Generic.List<T>":
                        return MapList(named, clr, CollectionShape.List, location, what);
                    case "System.Collections.Generic.IList<T>":
                        return MapList(named, clr, CollectionShape.IList, location, what);
                    case "System.Collections.Generic.IReadOnlyList<T>":
                        return MapList(named, clr, CollectionShape.IReadOnlyList, location, what);
                    case "System.Collections.Generic.IReadOnlyCollection<T>":
                        return MapList(
                            named,
                            clr,
                            CollectionShape.IReadOnlyCollection,
                            location,
                            what
                        );
                    case "System.Collections.Generic.IEnumerable<T>":
                        return MapList(named, clr, CollectionShape.IEnumerable, location, what);
                    case "System.Collections.Generic.Dictionary<TKey, TValue>":
                        return MapDictionary(
                            named,
                            clr,
                            CollectionShape.Dictionary,
                            location,
                            what
                        );
                    case "System.Collections.Generic.IDictionary<TKey, TValue>":
                        return MapDictionary(
                            named,
                            clr,
                            CollectionShape.IDictionary,
                            location,
                            what
                        );
                    case "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>":
                        return MapDictionary(
                            named,
                            clr,
                            CollectionShape.IReadOnlyDictionary,
                            location,
                            what
                        );
                    case "System.Collections.Generic.IAsyncEnumerable<T>":
                        return Unsupported(
                            type,
                            location,
                            what,
                            "IAsyncEnumerable<T> is only allowed as a method's direct return type"
                        );
                    case "System.Threading.Tasks.Task":
                    case "System.Threading.Tasks.Task<TResult>":
                    case "System.Threading.Tasks.ValueTask":
                    case "System.Threading.Tasks.ValueTask<TResult>":
                        return Unsupported(
                            type,
                            location,
                            what,
                            "tasks are only allowed as a method's direct return type"
                        );
                }
                if (named.TypeKind == Microsoft.CodeAnalysis.TypeKind.Error)
                    return Unsupported(type, location, what, "the type could not be resolved");
                if (!named.IsRecord)
                    return Unsupported(
                        type,
                        location,
                        what,
                        "classes and structs must be declared as records; use a record or record struct"
                    );
                if (named.IsGenericType)
                    return Unsupported(type, location, what, "generic records are not supported");
                return MapRecord(named, clr, location, what);
            }

            private TypeRef? MapList(
                INamedTypeSymbol named,
                string clr,
                CollectionShape shape,
                Location? location,
                string what
            )
            {
                var element = MapType(named.TypeArguments[0], location, what);
                return element is null
                    ? null
                    : new TypeRef(TypeKind.List, clr, Element: element, Shape: shape);
            }

            private TypeRef? MapDictionary(
                INamedTypeSymbol named,
                string clr,
                CollectionShape shape,
                Location? location,
                string what
            )
            {
                var keyType = named.TypeArguments[0];
                var key = MapType(keyType, location, what);
                var value = MapType(named.TypeArguments[1], location, what);
                if (key is null || value is null)
                    return null;
                if (key.Kind != TypeKind.String && !key.IsInteger)
                    return Unsupported(
                        keyType,
                        location,
                        what,
                        "dictionary keys must be string or an integer type"
                    );
                return new TypeRef(TypeKind.Map, clr, Element: value, Key: key, Shape: shape);
            }

            private static TypeKind? UnderlyingKind(SpecialType type) =>
                type switch
                {
                    SpecialType.System_SByte => TypeKind.I8,
                    SpecialType.System_Int16 => TypeKind.I16,
                    SpecialType.System_Int32 => TypeKind.I32,
                    SpecialType.System_Int64 => TypeKind.I64,
                    SpecialType.System_Byte => TypeKind.U8,
                    SpecialType.System_UInt16 => TypeKind.U16,
                    SpecialType.System_UInt32 => TypeKind.U32,
                    SpecialType.System_UInt64 => TypeKind.U64,
                    _ => null,
                };

            private bool Claim(INamedTypeSymbol named, string clr, Location? location, string what)
            {
                if (_claimed.TryGetValue(named.Name, out var existing))
                {
                    if (existing != clr)
                        Report(
                            "DNCH001",
                            what
                                + ": the contract refers to two types named '"
                                + named.Name
                                + "' ("
                                + existing
                                + " and "
                                + clr
                                + "); type names must be unique on the wire.",
                            location
                        );
                    return false;
                }
                _claimed.Add(named.Name, clr);
                return true;
            }

            private TypeRef? MapEnum(
                INamedTypeSymbol named,
                string clr,
                Location? location,
                string what
            )
            {
                var underlying = UnderlyingKind(
                    named.EnumUnderlyingType?.SpecialType ?? SpecialType.None
                );
                if (underlying is null)
                    return Unsupported(named, location, what, "unsupported enum underlying type");
                var reference = new TypeRef(
                    TypeKind.Enum,
                    clr,
                    Name: named.Name,
                    IsValueType: true
                );
                if (!Claim(named, clr, location, what))
                    return _claimed[named.Name] == clr ? reference : null;
                var members = new List<EnumMember>();
                foreach (var field in named.GetMembers().OfType<IFieldSymbol>())
                    if (field.IsConst && field.HasConstantValue)
                        members.Add(
                            new EnumMember(
                                field.Name,
                                Convert.ToString(field.ConstantValue, CultureInfo.InvariantCulture)
                                    ?? "0"
                            )
                        );
                _dtos[named.Name] = new DtoModel(
                    DtoKind.Enum,
                    named.Name,
                    clr,
                    false,
                    underlying.Value,
                    members.ToEquatable(),
                    EquatableArray<RecordMember>.Empty
                );
                return reference;
            }

            private TypeRef? MapRecord(
                INamedTypeSymbol named,
                string clr,
                Location? location,
                string what
            )
            {
                var reference = new TypeRef(
                    TypeKind.Record,
                    clr,
                    Name: named.Name,
                    IsValueType: named.IsValueType
                );
                if (!Claim(named, clr, location, what))
                    return _claimed[named.Name] == clr ? reference : null;
                var members = new List<RecordMember>();
                var wires = new HashSet<string>(StringComparer.Ordinal);
                var before = _diagnostics.Count;
                foreach (var parameter in PrimaryParameters(named))
                {
                    var property = named
                        .GetMembers()
                        .OfType<IPropertySymbol>()
                        .FirstOrDefault(p =>
                            p.Name == parameter.Name
                            || p.Name
                                == char.ToUpperInvariant(parameter.Name[0])
                                    + parameter.Name.Substring(1)
                        );
                    var memberLocation =
                        parameter.Locations.FirstOrDefault(l => l.Kind == LocationKind.SourceFile)
                        ?? location;
                    var memberWhat = "Record '" + named.Name + "' member '" + parameter.Name + "'";
                    var wire =
                        Attribute(parameter, ContractNames.NativeName) is not null
                        || property is null
                            ? ParameterWire(parameter, parameter.Name)
                        : Attribute(property, ContractNames.NativeName) is not null
                            ? ParameterWire(property, parameter.Name)
                        : LowerFirst(parameter.Name);
                    if (!CheckWireName(wire, memberWhat, memberLocation))
                        wire = parameter.Name;
                    if (!wires.Add(wire))
                        Report(
                            "DNCH010",
                            memberWhat
                                + " has the wire name '"
                                + wire
                                + "', which another member of '"
                                + named.Name
                                + "' already uses. Use [NativeName] to rename one.",
                            memberLocation
                        );
                    var type = MapType(parameter.Type, memberLocation, memberWhat);
                    DefaultValue? defaultValue = null;
                    if (type is not null && parameter.HasExplicitDefaultValue)
                        defaultValue = DefaultFor(
                            type,
                            parameter.ExplicitDefaultValue,
                            memberLocation,
                            memberWhat
                        );
                    if (type is not null)
                        members.Add(
                            new RecordMember(
                                parameter.Name,
                                property?.Name ?? parameter.Name,
                                wire,
                                type,
                                defaultValue
                            )
                        );
                }
                if (_diagnostics.Count > before)
                    return null;
                _dtos[named.Name] = new DtoModel(
                    DtoKind.Record,
                    named.Name,
                    clr,
                    named.IsValueType,
                    default,
                    EquatableArray<EnumMember>.Empty,
                    members.ToEquatable()
                );
                return reference;
            }

            /// <summary>The primary-constructor parameters of a record (empty when it has none).</summary>
            private static IReadOnlyList<IParameterSymbol> PrimaryParameters(
                INamedTypeSymbol record
            )
            {
                var candidates = record
                    .Constructors.Where(c =>
                        !c.IsStatic
                        && c.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal
                    )
                    // Only the synthesized copy constructor is excluded: the primary constructor of
                    // 'record R(R? Next)' also takes one parameter of its own type.
                    .Where(c =>
                        !(
                            c.IsImplicitlyDeclared
                            && c.Parameters.Length == 1
                            && SymbolEqualityComparer.Default.Equals(c.Parameters[0].Type, record)
                        )
                    )
                    .ToList();
                var primary =
                    candidates.FirstOrDefault(c =>
                        c.DeclaringSyntaxReferences.Any(r =>
                            r.GetSyntax() is RecordDeclarationSyntax
                        )
                    ) ?? candidates.OrderByDescending(c => c.Parameters.Length).FirstOrDefault();
                return primary?.Parameters
                    ?? (IReadOnlyList<IParameterSymbol>)Array.Empty<IParameterSymbol>();
            }

            // ---- defaults -----------------------------------------------------------------------

            private DefaultValue? DefaultFor(
                TypeRef type,
                object? value,
                Location? location,
                string what
            )
            {
                var result = ConvertDefault(type, value);
                if (result is null)
                    Report(
                        "DNCH009",
                        what
                            + ": the default value is not supported; use a literal, null, default or an enum member.",
                        location
                    );
                return result;
            }

            private DefaultValue? ConvertDefault(TypeRef type, object? value)
            {
                string Text(object? v) => Convert.ToString(v, CultureInfo.InvariantCulture) ?? "";
                switch (type.Kind)
                {
                    case TypeKind.Nullable:
                        return value is null
                            ? new DefaultValue("null", "null")
                            : ConvertDefault(type.Element!, value);
                    case TypeKind.Bool:
                        return value is bool flag
                            ? new DefaultValue(flag ? "true" : "false", flag ? "true" : "false")
                            : null;
                    case TypeKind.I8
                    or TypeKind.I16
                    or TypeKind.I32
                    or TypeKind.I64
                    or TypeKind.U8
                    or TypeKind.U16
                    or TypeKind.U32
                    or TypeKind.U64:
                        if (
                            value is null
                            || value is bool
                            || value is string
                            || value is double
                            || value is float
                            || value is decimal
                        )
                            return null;
                        var text = Text(value);
                        return new DefaultValue(text, IntegerCode(type.Kind, text));
                    case TypeKind.F32:
                        if (value is not float single)
                            return null;
                        return FloatDefault(single, true);
                    case TypeKind.F64:
                        if (value is not double number)
                            return null;
                        return FloatDefault(number, false);
                    case TypeKind.Decimal:
                        return value is decimal money
                            ? new DefaultValue(Text(money), "(" + Text(money) + "M)")
                            : null;
                    case TypeKind.String:
                        if (value is null)
                            return new DefaultValue("null", "null");
                        if (value is string s)
                        {
                            var literal = SymbolDisplay.FormatLiteral(s, true);
                            return new DefaultValue(literal, literal);
                        }
                        return null;
                    case TypeKind.Enum:
                        if (value is null || !_dtos.TryGetValue(type.Name!, out var dto))
                            return null;
                        var raw = Text(value);
                        foreach (var member in dto.EnumMembers)
                            if (member.Value == raw)
                                return new DefaultValue(
                                    dto.Name + "." + member.Name,
                                    type.Clr + "." + Escape(member.Name)
                                );
                        return null;
                    case TypeKind.Record:
                        if (value is null)
                            return _dtos.TryGetValue(type.Name!, out var record) && record.IsStruct
                                ? new DefaultValue("default", "default")
                                : new DefaultValue("null", "null");
                        return null;
                    case TypeKind.DateTime or TypeKind.Duration or TypeKind.Guid:
                        return value is null ? new DefaultValue("default", "default") : null;
                    case TypeKind.Bytes or TypeKind.Uri or TypeKind.List or TypeKind.Map:
                        return value is null
                            ? new DefaultValue(
                                type.IsValueType ? "default" : "null",
                                type.IsValueType ? "default" : "null"
                            )
                            : null;
                }
                return null;
            }

            private static DefaultValue FloatDefault(double value, bool single)
            {
                var type = single ? "float" : "double";
                if (double.IsNaN(value))
                    return new DefaultValue(
                        "NaN",
                        "global::System." + (single ? "Single" : "Double") + ".NaN"
                    );
                if (double.IsPositiveInfinity(value))
                    return new DefaultValue(
                        "Infinity",
                        "global::System." + (single ? "Single" : "Double") + ".PositiveInfinity"
                    );
                if (double.IsNegativeInfinity(value))
                    return new DefaultValue(
                        "-Infinity",
                        "global::System." + (single ? "Single" : "Double") + ".NegativeInfinity"
                    );
                var text = single
                    ? ((float)value).ToString("R", CultureInfo.InvariantCulture)
                    : value.ToString("R", CultureInfo.InvariantCulture);
                return new DefaultValue(
                    text,
                    "((" + type + ")" + text + (single ? "F" : "D") + ")"
                );
            }

            private static string IntegerCode(TypeKind kind, string text)
            {
                switch (kind)
                {
                    case TypeKind.I8:
                        return "((sbyte)" + text + ")";
                    case TypeKind.I16:
                        return "((short)" + text + ")";
                    case TypeKind.I32:
                        return "(" + text + ")";
                    case TypeKind.I64:
                        return "(" + text + "L)";
                    case TypeKind.U8:
                        return "((byte)" + text + ")";
                    case TypeKind.U16:
                        return "((ushort)" + text + ")";
                    case TypeKind.U32:
                        return "(" + text + "U)";
                    default:
                        return "(" + text + "UL)";
                }
            }
        }
    }
}
