using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DotNative.Contracts
{
    /// <summary>
    /// Emits the C++ half of the contracts (design section 11): <c>Platform/Windows/&lt;Plugin&gt;.Contracts.g.hpp</c>
    /// and <c>Platform/Linux/&lt;Plugin&gt;.Contracts.g.hpp</c> (identical), for whichever directories exist.
    /// </summary>
    /// <remarks>
    /// Rules, all documented in docs/plugin-channels.md:
    /// <list type="bullet">
    /// <item>C++ namespace: the longest common namespace prefix (by segment) of all contract interfaces,
    /// with '.' becoming '::'; <c>GeneratedContracts</c> when they share none (or live in the global
    /// namespace). Every generated type of a project lives in that one namespace, so type names must
    /// be unique across it (the wire already requires unique DTO names); clashes are reported.</item>
    /// <item>Records are ordered so every record follows the records it contains. A record that is only
    /// reachable through a list may be incomplete when used, as <c>std::vector</c> allows; mutually
    /// recursive records through lists are emitted as a group (forward declarations, structs, codec
    /// prototypes, codec definitions). A record that contains itself by value, through a nullable or a
    /// dictionary value, cannot exist in C++ and is reported as an error.</item>
    /// <item><c>List&lt;byte&gt;</c> (and every other list of byte) is rejected: the C++ codec maps
    /// <c>std::vector&lt;uint8_t&gt;</c> to the byte-string wire type, so it would not match the C# list of
    /// integers. Use <c>byte[]</c> or <c>ReadOnlyMemory&lt;byte&gt;</c>.</item>
    /// <item>Identifiers: the wire name, with a trailing '_' when it is a C++ keyword, a well-known
    /// platform macro (<c>min</c>, <c>max</c>, <c>near</c>, <c>interface</c>, <c>ERROR</c>, ...), starts
    /// with '_', or clashes with a generated top-level name.</item>
    /// </list>
    /// </remarks>
    public sealed class CppEmitter : INativeEmitter
    {
        private static readonly string[] Directories = { "Platform/Windows", "Platform/Linux" };

        public string Name => "cpp";

        public IReadOnlyList<GeneratedFile> Emit(ContractSet contracts, NativeEmitContext context)
        {
            var files = new List<GeneratedFile>();
            if (contracts.Contracts.Count == 0)
                return files;
            string? text = null;
            foreach (var directory in Directories)
            {
                if (!context.DirectoryExists(directory))
                    continue;
                text ??= Generate(contracts, context.PluginName);
                files.Add(new GeneratedFile(context.GeneratedPath(directory, "hpp"), text));
            }
            return files;
        }

        /// <summary>The text of Contracts.g.hpp for a set of contracts.</summary>
        /// <param name="contracts">The contracts to render.</param>
        /// <param name="pluginName">
        /// When the contracts share no C# namespace, the namespace becomes
        /// <c>GeneratedContracts::&lt;pluginName&gt;</c> so two plugins linked into one binary never
        /// define the same names in one namespace. Null keeps plain <c>GeneratedContracts</c>.
        /// </param>
        public static string Generate(ContractSet contracts, string? pluginName = null) =>
            new CppGenerator(contracts, pluginName).Run();
    }

    /// <summary>C++ spelling helpers, public so the unit tests can drive them directly.</summary>
    public static class CppSyntax
    {
        private static readonly HashSet<string> Reserved = new HashSet<string>(
            StringComparer.Ordinal
        )
        {
            // C++20 keywords and alternative tokens (a superset of C++17, so headers stay portable).
            "alignas",
            "alignof",
            "and",
            "and_eq",
            "asm",
            "auto",
            "bitand",
            "bitor",
            "bool",
            "break",
            "case",
            "catch",
            "char",
            "char8_t",
            "char16_t",
            "char32_t",
            "class",
            "compl",
            "concept",
            "const",
            "consteval",
            "constexpr",
            "constinit",
            "const_cast",
            "continue",
            "co_await",
            "co_return",
            "co_yield",
            "decltype",
            "default",
            "delete",
            "do",
            "double",
            "dynamic_cast",
            "else",
            "enum",
            "explicit",
            "export",
            "extern",
            "false",
            "float",
            "for",
            "friend",
            "goto",
            "if",
            "inline",
            "int",
            "long",
            "mutable",
            "namespace",
            "new",
            "noexcept",
            "not",
            "not_eq",
            "nullptr",
            "operator",
            "or",
            "or_eq",
            "private",
            "protected",
            "public",
            "register",
            "reinterpret_cast",
            "requires",
            "return",
            "short",
            "signed",
            "sizeof",
            "static",
            "static_assert",
            "static_cast",
            "struct",
            "switch",
            "template",
            "this",
            "thread_local",
            "throw",
            "true",
            "try",
            "typedef",
            "typeid",
            "typename",
            "union",
            "unsigned",
            "using",
            "virtual",
            "void",
            "volatile",
            "wchar_t",
            "while",
            "xor",
            "xor_eq",
            // Contextual keywords that are unsafe as names in generated declarations.
            "final",
            "override",
            // Names the generated code itself relies on.
            "std",
            "dotnative",
            // Macros of the C library, GNU and Windows headers that break declarations.
            "NULL",
            "EOF",
            "NAN",
            "INFINITY",
            "assert",
            "errno",
            "stdin",
            "stdout",
            "stderr",
            "linux",
            "unix",
            "i386",
            "major",
            "minor",
            "min",
            "max",
            "near",
            "far",
            "small",
            "huge",
            "pascal",
            "cdecl",
            "interface",
            "ERROR",
            "OPTIONAL",
            "IN",
            "OUT",
            "DELETE",
            "TRUE",
            "FALSE",
            "VOID",
            "CONST",
            "BOOL",
            "BYTE",
            "WORD",
            "DWORD",
            "FAR",
            "NEAR",
            "CALLBACK",
            "WINAPI",
            "ABSOLUTE",
            "RELATIVE",
            "TRANSPARENT",
            "OPAQUE",
            "STRICT",
        };

        /// <summary>
        /// A safe C++ identifier for a wire or C# name: non-ASCII characters become 'u' plus four hex
        /// digits, '__' collapses, a leading '_' (reserved) or digit is prefixed, and keywords, platform
        /// macros and the names in <paramref name="taken"/> get a trailing '_'.
        /// </summary>
        public static string Identifier(string name, ISet<string>? taken = null)
        {
            var builder = new StringBuilder();
            foreach (var c in name)
                if (
                    (c >= 'a' && c <= 'z')
                    || (c >= 'A' && c <= 'Z')
                    || (c >= '0' && c <= '9')
                    || c == '_'
                )
                    builder.Append(c);
                else
                    builder
                        .Append('u')
                        .Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
            var id = builder.ToString();
            while (id.Contains("__"))
                id = id.Replace("__", "_");
            if (id.Length == 0)
                id = "unnamed";
            if (id[0] == '_')
                id = "u" + id;
            else if (id[0] >= '0' && id[0] <= '9')
                id = "n" + id;
            return Reserved.Contains(id) || (taken?.Contains(id) ?? false) ? id + "_" : id;
        }

        /// <summary>A narrow C++ string literal: ASCII printable text as is, everything else as octal UTF-8 bytes.</summary>
        public static string StringLiteral(string text)
        {
            var builder = new StringBuilder("\"");
            foreach (var b in new UTF8Encoding(false).GetBytes(text))
                switch (b)
                {
                    case (byte)'\\':
                        builder.Append("\\\\");
                        break;
                    case (byte)'"':
                        builder.Append("\\\"");
                        break;
                    case (byte)'\n':
                        builder.Append("\\n");
                        break;
                    case (byte)'\r':
                        builder.Append("\\r");
                        break;
                    case (byte)'\t':
                        builder.Append("\\t");
                        break;
                    case (byte)'?': // never form a trigraph
                        builder.Append("\\?");
                        break;
                    default:
                        if (b >= 0x20 && b < 0x7f)
                            builder.Append((char)b);
                        else
                            builder.Append('\\').Append(Convert.ToString(b, 8).PadLeft(3, '0'));
                        break;
                }
            return builder.Append('"').ToString();
        }

        /// <summary>The string a C# string-literal default value (<see cref="DefaultValue.Text"/>) denotes.</summary>
        public static string UnquoteCSharp(string literal)
        {
            if (
                SyntaxFactory.ParseExpression(literal) is LiteralExpressionSyntax
                {
                    RawKind: (int)SyntaxKind.StringLiteralExpression
                } syntax
            )
                return syntax.Token.ValueText;
            throw new InvalidOperationException(
                "Cannot read the string default value " + literal + "."
            );
        }

        private static readonly Regex FloatText = new Regex(
            @"^-?[0-9]+(\.[0-9]+)?(E[+-]?[0-9]+)?$",
            RegexOptions.CultureInvariant
        );

        /// <summary>A floating-point literal from the canonical round-trip text (NaN, Infinity, -Infinity or digits).</summary>
        public static string FloatLiteral(string text, bool single)
        {
            var type = single ? "float" : "double";
            switch (text)
            {
                case "NaN":
                    return "std::numeric_limits<" + type + ">::quiet_NaN()";
                case "Infinity":
                    return "std::numeric_limits<" + type + ">::infinity()";
                case "-Infinity":
                    return "-std::numeric_limits<" + type + ">::infinity()";
            }
            if (!FloatText.IsMatch(text))
                throw new InvalidOperationException("Unsupported floating-point default " + text);
            var literal = text.IndexOfAny(new[] { '.', 'E' }) < 0 ? text + ".0" : text;
            return single ? literal + "f" : literal;
        }

        /// <summary>An integer literal of the C++ type for <paramref name="kind"/>, with the matching suffix.</summary>
        public static string IntegerLiteral(TypeKind kind, string text)
        {
            if (
                !BigInteger.TryParse(
                    text,
                    NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture,
                    out var value
                )
            )
                throw new InvalidOperationException("Unsupported integer default " + text);
            switch (kind)
            {
                case TypeKind.I64:
                    return value == long.MinValue
                        ? "(-9223372036854775807LL - 1)"
                        : value.ToString(CultureInfo.InvariantCulture) + "LL";
                case TypeKind.I32:
                    return value == int.MinValue
                        ? "(-2147483647 - 1)"
                        : value.ToString(CultureInfo.InvariantCulture);
                case TypeKind.U32:
                    return value.ToString(CultureInfo.InvariantCulture) + "U";
                case TypeKind.U64:
                    return value.ToString(CultureInfo.InvariantCulture) + "ULL";
                default:
                    return value.ToString(CultureInfo.InvariantCulture);
            }
        }

        /// <summary>An enumerator value: the signed 64-bit interpretation, as the wire carries it.</summary>
        public static string EnumeratorValue(TypeKind underlying, string text)
        {
            if (
                !BigInteger.TryParse(
                    text,
                    NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture,
                    out var value
                )
            )
                throw new InvalidOperationException("Unsupported enum value " + text);
            if (underlying == TypeKind.U64 && value > long.MaxValue)
                value -= BigInteger.One << 64;
            return value == long.MinValue
                ? "(-9223372036854775807LL - 1)"
                : value.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>The C++ integer type of an enum's declared underlying type (decoding range-checks against it).</summary>
        public static string IntegerType(TypeKind kind) =>
            kind switch
            {
                TypeKind.I8 => "int8_t",
                TypeKind.I16 => "int16_t",
                TypeKind.I32 => "int32_t",
                TypeKind.I64 => "int64_t",
                TypeKind.U8 => "uint8_t",
                TypeKind.U16 => "uint16_t",
                TypeKind.U32 => "uint32_t",
                TypeKind.U64 => "uint64_t",
                _ => throw new ArgumentOutOfRangeException(nameof(kind)),
            };
    }

    internal sealed class CppGenerator
    {
        private readonly ContractSet _set;
        private readonly Dictionary<string, DtoModel> _dtos;
        private readonly HashSet<string> _top = new HashSet<string>(StringComparer.Ordinal);
        private readonly StringBuilder _out = new StringBuilder();
        private string _where = "";

        private readonly string? _pluginName;

        internal CppGenerator(ContractSet set, string? pluginName = null)
        {
            _set = set;
            _pluginName = pluginName;
            _dtos = set.Dtos.ToDictionary(d => d.Name, StringComparer.Ordinal);
        }

        // ---- names ----------------------------------------------------------------------------

        private string Id(string name) => CppSyntax.Identifier(name, _top);

        private string TypeName(string name) => CppSyntax.Identifier(name);

        private string ClassName(ContractModel contract) => CppSyntax.Identifier(contract.BaseName);

        private string NamespaceOf(ContractSet set)
        {
            var lists = set
                .Contracts.Select(c =>
                    c.Namespace.Length == 0
                        ? new string[0]
                        : c.Namespace.Split('.').Where(s => s.Length > 0).ToArray()
                )
                .ToList();
            var common = new List<string>();
            for (var i = 0; lists.Count > 0; i++)
            {
                if (lists.Any(l => l.Length <= i))
                    break;
                var segment = lists[0][i];
                if (lists.Any(l => l[i] != segment))
                    break;
                common.Add(segment);
            }
            return common.Count == 0
                ? _pluginName is null
                    ? "GeneratedContracts"
                    : "GeneratedContracts::"
                        + CppSyntax.Identifier(_pluginName.Replace('.', '_').Replace('-', '_'))
                : string.Join("::", common.Select(s => CppSyntax.Identifier(s)));
        }

        private void RegisterTopLevel(string name, string what)
        {
            if (!_top.Add(name))
                throw new InvalidOperationException(
                    "C++ generation: "
                        + what
                        + " would be named '"
                        + name
                        + "', which another generated declaration already uses. "
                        + "Rename one of them (C++ shares one namespace for all contracts of a project)."
                );
        }

        // ---- types ----------------------------------------------------------------------------

        private string Type(TypeRef type)
        {
            switch (type.Kind)
            {
                case TypeKind.Bool:
                    return "bool";
                case TypeKind.I8:
                case TypeKind.I16:
                case TypeKind.I32:
                case TypeKind.I64:
                case TypeKind.U8:
                case TypeKind.U16:
                case TypeKind.U32:
                case TypeKind.U64:
                    return CppSyntax.IntegerType(type.Kind);
                case TypeKind.F32:
                    return "float";
                case TypeKind.F64:
                    return "double";
                case TypeKind.Decimal:
                case TypeKind.String:
                case TypeKind.Guid:
                case TypeKind.Uri:
                    return "std::string";
                case TypeKind.Bytes:
                    return "std::vector<uint8_t>";
                case TypeKind.DateTime:
                    return "dotnative::DateTime";
                case TypeKind.Duration:
                    return "dotnative::Duration";
                case TypeKind.Enum:
                case TypeKind.Record:
                    return TypeName(type.Name!);
                case TypeKind.Nullable:
                    return "std::optional<" + Type(type.Element!) + ">";
                case TypeKind.List:
                    if (type.Element!.Kind == TypeKind.U8)
                        throw new InvalidOperationException(
                            "C++ generation: "
                                + _where
                                + " is declared as "
                                + type.Clr
                                + ", a list of byte. The C++ codec maps std::vector<uint8_t> to the "
                                + "byte-string wire type, which does not match a C# list of integers. "
                                + "Use byte[] or ReadOnlyMemory<byte> instead."
                        );
                    return "std::vector<" + Type(type.Element) + ">";
                case TypeKind.Map:
                    return "std::map<" + Type(type.Key!) + ", " + Type(type.Element!) + ">";
                default:
                    throw new ArgumentOutOfRangeException(nameof(type));
            }
        }

        private static bool ByValue(TypeRef type) =>
            type.IsInteger
            || type.Kind is TypeKind.Bool or TypeKind.F32 or TypeKind.F64 or TypeKind.Enum;

        /// <summary>The parameter type: by value for scalars and enums, const reference otherwise.</summary>
        private string ParameterType(TypeRef type) =>
            ByValue(type) ? Type(type) : "const " + Type(type) + " &";

        private static string Join(string type, string name) =>
            type.EndsWith("&", StringComparison.Ordinal) ? type + name : type + " " + name;

        private string Default(TypeRef type, DefaultValue value)
        {
            var kind = type.Kind;
            if (kind == TypeKind.Nullable)
                return value.Text == "null" ? "std::nullopt" : Default(type.Element!, value);
            switch (kind)
            {
                case TypeKind.Bool:
                    return value.Text;
                case TypeKind.F32:
                    return CppSyntax.FloatLiteral(value.Text, true);
                case TypeKind.F64:
                    return CppSyntax.FloatLiteral(value.Text, false);
                case TypeKind.Decimal:
                    return CppSyntax.StringLiteral(value.Text);
                case TypeKind.String:
                    return value.Text == "null"
                        ? "std::string()"
                        : CppSyntax.StringLiteral(CppSyntax.UnquoteCSharp(value.Text));
                case TypeKind.Guid:
                    return CppSyntax.StringLiteral("00000000-0000-0000-0000-000000000000");
                case TypeKind.Uri:
                    return "std::string()";
                case TypeKind.DateTime:
                    // default(DateTimeOffset) is 0001-01-01T00:00:00+00:00.
                    return "dotnative::DateTime{-621355968000000000LL, 0}";
                case TypeKind.Duration:
                    return "dotnative::Duration{}";
                case TypeKind.Enum:
                {
                    var member = value.Text.Substring(value.Text.LastIndexOf('.') + 1);
                    return TypeName(type.Name!) + "::" + CppSyntax.Identifier(member);
                }
                case TypeKind.Bytes:
                case TypeKind.List:
                case TypeKind.Map:
                case TypeKind.Record:
                    return Type(type) + "()";
                default:
                    if (type.IsInteger)
                        return CppSyntax.IntegerLiteral(kind, value.Text);
                    throw new InvalidOperationException(
                        "C++ generation: " + _where + " has an unsupported default value."
                    );
            }
        }

        // ---- record ordering ------------------------------------------------------------------

        private sealed class Edge
        {
            public Edge(string target, bool strong)
            {
                Target = target;
                Strong = strong;
            }

            public string Target { get; }

            public bool Strong { get; set; }
        }

        private static void Collect(TypeRef type, bool weak, List<Edge> edges)
        {
            switch (type.Kind)
            {
                case TypeKind.Record:
                    var existing = edges.FirstOrDefault(e => e.Target == type.Name);
                    if (existing is null)
                        edges.Add(new Edge(type.Name!, !weak));
                    else if (!weak)
                        existing.Strong = true;
                    break;
                case TypeKind.Nullable:
                case TypeKind.Map:
                    Collect(type.Element!, weak, edges);
                    break;
                case TypeKind.List:
                    // std::vector may hold an incomplete type while it is declared.
                    Collect(type.Element!, true, edges);
                    break;
            }
        }

        private sealed class Unit
        {
            public List<DtoModel> Records { get; } = new List<DtoModel>();
        }

        private List<Unit> OrderRecords()
        {
            var records = _set
                .Dtos.Where(d => d.Kind == DtoKind.Record)
                .OrderBy(d => d.Name, StringComparer.Ordinal)
                .ToList();
            var graph = new Dictionary<string, List<Edge>>(StringComparer.Ordinal);
            foreach (var record in records)
            {
                var edges = new List<Edge>();
                foreach (var member in record.Members)
                    Collect(member.Type, false, edges);
                graph[record.Name] = edges;
            }
            foreach (var record in records)
            {
                foreach (var edge in graph[record.Name])
                    if (edge.Target == record.Name && edge.Strong)
                        throw new InvalidOperationException(
                            "C++ generation: record '"
                                + record.Name
                                + "' contains itself by value (through a nullable member or a dictionary value). "
                                + "C++ cannot define that type; only a list may refer back to its own record."
                        );
            }

            // Tarjan; components come out dependencies first, singletons in DFS post-order.
            var index = new Dictionary<string, int>(StringComparer.Ordinal);
            var low = new Dictionary<string, int>(StringComparer.Ordinal);
            var onStack = new HashSet<string>(StringComparer.Ordinal);
            var stack = new Stack<string>();
            var components = new List<List<string>>();
            var counter = 0;

            void Visit(string name)
            {
                index[name] = low[name] = counter++;
                stack.Push(name);
                onStack.Add(name);
                foreach (var edge in graph[name])
                {
                    if (edge.Target == name)
                        continue;
                    if (!index.ContainsKey(edge.Target))
                    {
                        Visit(edge.Target);
                        low[name] = Math.Min(low[name], low[edge.Target]);
                    }
                    else if (onStack.Contains(edge.Target))
                        low[name] = Math.Min(low[name], index[edge.Target]);
                }
                if (low[name] == index[name])
                {
                    var component = new List<string>();
                    string top;
                    do
                    {
                        top = stack.Pop();
                        onStack.Remove(top);
                        component.Add(top);
                    } while (top != name);
                    component.Reverse();
                    components.Add(component);
                }
            }

            foreach (var record in records)
                if (!index.ContainsKey(record.Name))
                    Visit(record.Name);

            var units = new List<Unit>();
            foreach (var component in components)
            {
                var unit = new Unit();
                if (component.Count == 1)
                    unit.Records.Add(_dtos[component[0]]);
                else
                    foreach (var name in OrderByStrongEdges(component, graph))
                        unit.Records.Add(_dtos[name]);
                units.Add(unit);
            }
            return units;
        }

        /// <summary>Orders one cycle so every record follows those it must contain by value.</summary>
        private static List<string> OrderByStrongEdges(
            List<string> component,
            Dictionary<string, List<Edge>> graph
        )
        {
            var members = new HashSet<string>(component, StringComparer.Ordinal);
            var state = new Dictionary<string, int>(StringComparer.Ordinal);
            var result = new List<string>();
            var path = new List<string>();

            void Visit(string name)
            {
                state[name] = 1;
                path.Add(name);
                foreach (var edge in graph[name])
                {
                    if (!edge.Strong || !members.Contains(edge.Target))
                        continue;
                    if (state.TryGetValue(edge.Target, out var seen))
                    {
                        if (seen == 1)
                        {
                            var cycle = path.Skip(path.IndexOf(edge.Target)).Append(edge.Target);
                            throw new InvalidOperationException(
                                "C++ generation: records contain each other by value ("
                                    + string.Join(" -> ", cycle)
                                    + "). C++ cannot define these types; break the cycle with a list."
                            );
                        }
                        continue;
                    }
                    Visit(edge.Target);
                }
                path.RemoveAt(path.Count - 1);
                state[name] = 2;
                result.Add(name);
            }

            foreach (var name in component.OrderBy(n => n, StringComparer.Ordinal))
                if (!state.ContainsKey(name))
                    Visit(name);
            return result;
        }

        // ---- output ---------------------------------------------------------------------------

        private void Line(string text = "")
        {
            if (text.Length > 0)
                _out.Append(text);
            _out.Append('\n');
        }

        internal string Run()
        {
            var channels = _set
                .Contracts.Where(c => c.Direction == ContractDirection.Channel)
                .ToList();
            var callbacks = _set
                .Contracts.Where(c => c.Direction == ContractDirection.Callback)
                .ToList();
            var contracts = channels.Concat(callbacks).ToList();

            // Reserve every top-level name first so parameters and members can avoid them.
            foreach (var dto in _set.Dtos)
                RegisterTopLevel(TypeName(dto.Name), "type '" + dto.Name + "'");
            foreach (var error in _set.Errors)
                RegisterTopLevel(TypeName(error.Name), "error type '" + error.Name + "'");
            foreach (var contract in channels)
            {
                var name = ClassName(contract);
                RegisterTopLevel(name, "interface '" + contract.InterfaceName + "'");
                RegisterTopLevel(
                    name + "Contract",
                    "the contract constant of '" + contract.InterfaceName + "'"
                );
                RegisterTopLevel(
                    "Register" + name,
                    "the registration function of '" + contract.InterfaceName + "'"
                );
            }
            foreach (var contract in callbacks)
                RegisterTopLevel(ClassName(contract), "callback '" + contract.InterfaceName + "'");

            var units = OrderRecords();

            Line("// Generated by 'dotnative plugin generate'. Do not edit.");
            foreach (var contract in contracts)
                Line(
                    "// contract "
                        + contract.Name
                        + " v"
                        + contract.Version.ToString(CultureInfo.InvariantCulture)
                        + " "
                        + contract.Hash
                );
            Line("#pragma once");
            Line("#include <DotNativeContracts.hpp>");
            Line();
            Line("namespace " + NamespaceOf(_set) + " {");
            Line();

            var enums = _set
                .Dtos.Where(d => d.Kind == DtoKind.Enum)
                .OrderBy(d => d.Name, StringComparer.Ordinal)
                .ToList();
            if (enums.Count > 0 || units.Count > 0)
            {
                Line("// Types");
                Line();
                foreach (var dto in enums)
                {
                    EmitEnum(dto);
                    Line();
                }
                foreach (var unit in units)
                {
                    if (unit.Records.Count == 1)
                        EmitRecord(unit.Records[0], true, true);
                    else
                        EmitGroup(unit);
                    Line();
                }
            }

            if (_set.Errors.Count > 0)
            {
                Line("// Errors");
                Line();
                foreach (var error in _set.Errors)
                {
                    var name = TypeName(error.Name);
                    Line("struct " + name + " : dotnative::ChannelError {");
                    Line(
                        "  explicit "
                            + name
                            + "(const std::string &message, dotnative::Value details = {})"
                    );
                    Line(
                        "      : dotnative::ChannelError("
                            + CppSyntax.StringLiteral(error.Code)
                            + ", message, std::move(details)) {}"
                    );
                    Line("};");
                    Line();
                }
            }

            foreach (var contract in channels)
            {
                EmitChannel(contract);
                Line();
            }
            foreach (var contract in callbacks)
            {
                EmitHost(contract);
                Line();
            }

            Line("} // namespace " + NamespaceOf(_set));
            return _out.ToString();
        }

        private void EmitEnum(DtoModel dto)
        {
            var name = TypeName(dto.Name);
            Line("enum class " + name + " : int64_t {");
            foreach (var member in dto.EnumMembers)
                Line(
                    "  "
                        + CppSyntax.Identifier(member.Name)
                        + " = "
                        + CppSyntax.EnumeratorValue(dto.Underlying, member.Value)
                        + ","
                );
            Line("};");
            var underlying = CppSyntax.IntegerType(dto.Underlying);
            Line(
                "inline "
                    + name
                    + " ChannelDecode(const dotnative::Reader &reader, "
                    + name
                    + " *) {"
            );
            Line(
                "  return static_cast<"
                    + name
                    + ">(dotnative::ChannelCodec<"
                    + underlying
                    + ">::Decode(reader));"
            );
            Line("}");
            Line("inline dotnative::Value ChannelEncode(" + name + " value) {");
            Line("  return dotnative::Value(static_cast<int64_t>(value));");
            Line("}");
        }

        private string MemberId(DtoModel record, RecordMember member)
        {
            var id = Id(member.Wire);
            return id == TypeName(record.Name) ? id + "_" : id;
        }

        private void EmitRecord(DtoModel record, bool structure, bool codec)
        {
            var name = TypeName(record.Name);
            if (structure)
            {
                Line("struct " + name + " {");
                foreach (var member in record.Members)
                {
                    _where = "member '" + member.Wire + "' of record '" + record.Name + "'";
                    var type = Type(member.Type);
                    Line(
                        "  "
                            + type
                            + " "
                            + MemberId(record, member)
                            + (
                                member.Default is null
                                    ? "{}"
                                    : " = " + Default(member.Type, member.Default)
                            )
                            + ";"
                    );
                }
                Line("};");
            }
            if (!codec)
                return;
            EmitDecode(record);
            EmitEncode(record);
        }

        private void EmitGroup(Unit unit)
        {
            foreach (var record in unit.Records)
                Line("struct " + TypeName(record.Name) + ";");
            Line();
            foreach (var record in unit.Records)
            {
                EmitRecord(record, true, false);
                Line();
            }
            foreach (var record in unit.Records)
            {
                var name = TypeName(record.Name);
                Line(
                    "inline "
                        + name
                        + " ChannelDecode(const dotnative::Reader &reader, "
                        + name
                        + " *);"
                );
                Line("inline dotnative::Value ChannelEncode(const " + name + " &value);");
            }
            Line();
            for (var i = 0; i < unit.Records.Count; i++)
            {
                EmitDecode(unit.Records[i]);
                EmitEncode(unit.Records[i]);
                if (i < unit.Records.Count - 1)
                    Line();
            }
        }

        private void EmitDecode(DtoModel record)
        {
            var name = TypeName(record.Name);
            Line(
                "inline "
                    + name
                    + " ChannelDecode(const dotnative::Reader &reader, "
                    + name
                    + " *) {"
            );
            if (record.Members.Count == 0)
            {
                Line("  (void)reader.Map();");
                Line("  return " + name + "();");
            }
            else
            {
                Line("  " + name + " value;");
                foreach (var member in record.Members)
                {
                    _where = "member '" + member.Wire + "' of record '" + record.Name + "'";
                    var type = Type(member.Type);
                    var wire = CppSyntax.StringLiteral(member.Wire);
                    var read = member.Default is null
                        ? "reader.Read<" + type + ">(" + wire + ")"
                        : "reader.ReadOr<"
                            + type
                            + ">("
                            + wire
                            + ", "
                            + Default(member.Type, member.Default)
                            + ")";
                    Line("  value." + MemberId(record, member) + " = " + read + ";");
                }
                Line("  return value;");
            }
            Line("}");
        }

        private void EmitEncode(DtoModel record)
        {
            var name = TypeName(record.Name);
            Line(
                "inline dotnative::Value ChannelEncode(const "
                    + name
                    + " &"
                    + (record.Members.Count == 0 ? "" : "value")
                    + ") {"
            );
            Line("  return dotnative::Value(dotnative::Value::Map{");
            foreach (var member in record.Members)
            {
                _where = "member '" + member.Wire + "' of record '" + record.Name + "'";
                Line(
                    "      {"
                        + CppSyntax.StringLiteral(member.Wire)
                        + ", dotnative::ChannelCodec<"
                        + Type(member.Type)
                        + ">::Encode(value."
                        + MemberId(record, member)
                        + ")},"
                );
            }
            Line("  });");
            Line("}");
        }

        // ---- contracts ------------------------------------------------------------------------

        private string Where(ContractModel contract, MethodModel method) =>
            "method '" + contract.InterfaceName + "." + method.Name + "'";

        /// <summary>Parameters of a method as C++ declarations; defaults only when nothing follows them.</summary>
        private List<(string Id, string Declaration, ParameterModel Model)> Parameters(
            ContractModel contract,
            MethodModel method,
            bool defaults
        )
        {
            var result = new List<(string, string, ParameterModel)>();
            foreach (var parameter in method.Parameters)
            {
                _where = Where(contract, method) + " parameter '" + parameter.Wire + "'";
                var id = Id(parameter.Wire);
                var declaration = Join(ParameterType(parameter.Type), id);
                if (defaults && parameter.Default is not null)
                    declaration += " = " + Default(parameter.Type, parameter.Default);
                result.Add((id, declaration, parameter));
            }
            return result;
        }

        private string ResultType(ContractModel contract, MethodModel method)
        {
            _where = Where(contract, method) + " result";
            return method.Result is null ? "void" : Type(method.Result);
        }

        /// <summary>A name for the trailing completer, sink or callback that no parameter uses.</summary>
        private static string Free(string name, IEnumerable<string> used)
        {
            var taken = new HashSet<string>(used, StringComparer.Ordinal);
            while (taken.Contains(name))
                name += "_";
            return name;
        }

        private void EmitChannel(ContractModel contract)
        {
            var name = ClassName(contract);
            var constant = name + "Contract";
            Line(
                "// "
                    + contract.Name
                    + " v"
                    + contract.Version.ToString(CultureInfo.InvariantCulture)
            );
            Line();
            Line("class " + name + " {");
            Line("public:");
            Line("  virtual ~" + name + "() = default;");
            foreach (var method in contract.Methods)
            {
                var id = Id(method.Wire);
                var trailing = method.Kind != MethodKind.Sync;
                var parameters = Parameters(contract, method, !trailing)
                    .Select(p => p.Declaration)
                    .ToList();
                var used = method.Parameters.Select(p => Id(p.Wire)).ToList();
                var result = ResultType(contract, method);
                if (method.Kind == MethodKind.Async && method.Thread == ThreadKind.Background)
                    Line("  // [Background]: called on a worker thread.");
                switch (method.Kind)
                {
                    case MethodKind.Sync:
                        Line(
                            "  virtual "
                                + result
                                + " "
                                + id
                                + "("
                                + string.Join(", ", parameters)
                                + ") = 0;"
                        );
                        break;
                    case MethodKind.Async:
                        parameters.Add(
                            "dotnative::Completer<" + result + "> " + Free("result", used)
                        );
                        Line(
                            "  virtual void " + id + "(" + string.Join(", ", parameters) + ") = 0;"
                        );
                        break;
                    default:
                        parameters.Add(
                            "dotnative::StreamSink<" + result + "> " + Free("sink", used)
                        );
                        Line(
                            "  virtual std::function<void()> "
                                + id
                                + "("
                                + string.Join(", ", parameters)
                                + ") = 0;"
                        );
                        break;
                }
            }
            Line("};");
            Line();
            var hash = CppSyntax.StringLiteral(contract.Hash);
            var constantPrefix = "inline const dotnative::ChannelContract " + constant + "{";
            Line(
                constantPrefix
                    + CppSyntax.StringLiteral(contract.Name)
                    + ", "
                    + contract.Version.ToString(CultureInfo.InvariantCulture)
                    + ","
            );
            Line(new string(' ', constantPrefix.Length) + hash + "};");
            Line();
            var registerPrefix = "inline void Register" + name + "(";
            Line(registerPrefix + "const dotnative::PluginRegistrar &registrar,");
            Line(
                new string(' ', registerPrefix.Length)
                    + "std::shared_ptr<"
                    + name
                    + "> implementation) {"
            );
            Line("  auto _impl = std::move(implementation);");
            if (contract.Methods.Count == 0)
                Line("  (void)_impl;");
            if (contract.Methods.Any(m => m.Kind != MethodKind.Stream))
                Line(
                    "  auto &_channel = registrar.Channel("
                        + constant
                        + ".name, "
                        + constant
                        + ".version);"
                );
            Line("  dotnative::RegisterMeta(registrar, " + constant + ");");
            foreach (var method in contract.Methods)
                EmitHandler(contract, method, constant);
            Line("}");
        }

        private void EmitHandler(ContractModel contract, MethodModel method, string constant)
        {
            var id = Id(method.Wire);
            var wire = CppSyntax.StringLiteral(method.Wire);
            var parameters = Parameters(contract, method, false);
            var used = parameters.Select(p => p.Id).ToList();
            var result = ResultType(contract, method);
            var arguments = parameters.Count == 0 ? "" : "_arguments";
            var names = string.Join(", ", used);

            void Reads(string indent)
            {
                if (parameters.Count == 0)
                    return;
                Line(
                    indent + "auto _args = dotnative::Reader::Arguments(_arguments, " + wire + ");"
                );
                foreach (var (pid, _, model) in parameters)
                {
                    _where = Where(contract, method) + " parameter '" + model.Wire + "'";
                    var type = Type(model.Type);
                    var key = CppSyntax.StringLiteral(model.Wire);
                    Line(
                        indent
                            + "auto "
                            + pid
                            + " = "
                            + (
                                model.Default is null
                                    ? "_args.Read<" + type + ">(" + key + ")"
                                    : "_args.ReadOr<"
                                        + type
                                        + ">("
                                        + key
                                        + ", "
                                        + Default(model.Type, model.Default)
                                        + ")"
                            )
                            + ";"
                    );
                }
            }

            if (method.Kind == MethodKind.Stream)
            {
                Line("  dotnative::RegisterStream<" + result + ">(");
                Line("      registrar, " + constant + ", " + wire + ",");
                Line("      [_impl](const dotnative::Value &" + arguments + ",");
                Line(
                    "              dotnative::StreamSink<"
                        + result
                        + "> _sink) -> std::function<void()> {"
                );
                Reads("        ");
                Line("        return _impl->" + id + "(" + Append(names, "_sink") + ");");
                Line("      });");
                return;
            }

            Line(
                "  _channel.Handle("
                    + wire
                    + ", [_impl](const dotnative::Value &"
                    + arguments
                    + ", std::shared_ptr<dotnative::Reply> _reply) {"
            );
            switch (method.Kind)
            {
                case MethodKind.Sync:
                    Line("    dotnative::CallSync(_reply, [&]() -> dotnative::Value {");
                    Reads("      ");
                    if (method.Result is null)
                    {
                        Line("      _impl->" + id + "(" + names + ");");
                        Line("      return dotnative::Value();");
                    }
                    else
                        Line(
                            "      return dotnative::ChannelCodec<"
                                + result
                                + ">::Encode(_impl->"
                                + id
                                + "("
                                + names
                                + "));"
                        );
                    Line("    });");
                    break;
                case MethodKind.Async when method.Thread == ThreadKind.Main:
                    Line(
                        "    dotnative::CallAsync<"
                            + result
                            + ">(_reply, [&](dotnative::Completer<"
                            + result
                            + "> _result) {"
                    );
                    Reads("      ");
                    Line("      _impl->" + id + "(" + Append(names, "_result") + ");");
                    Line("    });");
                    break;
                default:
                    Line(
                        "    dotnative::CallBackground<"
                            + result
                            + ">(_reply, [&, _impl]() -> std::function<void(dotnative::Completer<"
                            + result
                            + ">)> {"
                    );
                    Reads("      ");
                    Line(
                        "      return ["
                            + Append("_impl", names)
                            + "](dotnative::Completer<"
                            + result
                            + "> _result) {"
                    );
                    Line("        _impl->" + id + "(" + Append(names, "_result") + ");");
                    Line("      };");
                    Line("    });");
                    break;
            }
            Line("  });");
        }

        private static string Append(string list, string item) =>
            list.Length == 0 ? item
            : item.Length == 0 ? list
            : list + ", " + item;

        private void EmitHost(ContractModel contract)
        {
            var name = ClassName(contract);
            Line(
                "// "
                    + contract.Name
                    + " v"
                    + contract.Version.ToString(CultureInfo.InvariantCulture)
            );
            Line();
            Line("namespace " + name + " {");
            var prefix = "inline const dotnative::ChannelContract Contract{";
            Line(
                prefix
                    + CppSyntax.StringLiteral(contract.Name)
                    + ", "
                    + contract.Version.ToString(CultureInfo.InvariantCulture)
                    + ","
            );
            Line(new string(' ', prefix.Length) + CppSyntax.StringLiteral(contract.Hash) + "};");
            Line("inline void Register(const dotnative::PluginRegistrar &registrar) {");
            Line("  dotnative::HostCall::Register(registrar, Contract);");
            Line("}");
            foreach (var method in contract.Methods)
            {
                Line();
                var id = Id(method.Wire);
                if (id == "Contract" || id == "Register")
                    id += "_";
                var wire = CppSyntax.StringLiteral(method.Wire);
                var async = method.Kind == MethodKind.Async;
                var parameters = Parameters(contract, method, !async);
                var result = ResultType(contract, method);
                var map =
                    parameters.Count == 0
                        ? "dotnative::Value::Map{}"
                        : "dotnative::Value::Map{"
                            + string.Join(
                                ", ",
                                parameters.Select(p =>
                                {
                                    _where =
                                        Where(contract, method)
                                        + " parameter '"
                                        + p.Model.Wire
                                        + "'";
                                    return "{"
                                        + CppSyntax.StringLiteral(p.Model.Wire)
                                        + ", dotnative::ChannelCodec<"
                                        + Type(p.Model.Type)
                                        + ">::Encode("
                                        + p.Id
                                        + ")}";
                                })
                            )
                            + "}";
                var declarations = parameters.Select(p => p.Declaration).ToList();
                if (async)
                {
                    var callback = Free("callback", parameters.Select(p => p.Id));
                    declarations.Add(
                        "std::function<void(dotnative::Result<" + result + ">)> " + callback
                    );
                    Line(
                        "inline std::function<void()> "
                            + id
                            + "("
                            + string.Join(", ", declarations)
                            + ") {"
                    );
                    Line(
                        "  return dotnative::HostCall::InvokeAsync<"
                            + result
                            + ">(Contract, "
                            + wire
                            + ", "
                            + map
                            + ", std::move("
                            + callback
                            + "));"
                    );
                    Line("}");
                    continue;
                }
                Line("inline " + result + " " + id + "(" + string.Join(", ", declarations) + ") {");
                var thread = method.Thread == ThreadKind.Background ? "Any" : "Main";
                var call = "dotnative::HostCall::Invoke(Contract, " + wire + ", " + map + ",";
                var continuation = new string(
                    ' ',
                    "  auto _value = dotnative::HostCall::Invoke(".Length
                );
                if (method.Result is null)
                {
                    Line("  " + call);
                    Line(
                        new string(' ', "  dotnative::HostCall::Invoke(".Length)
                            + "dotnative::HostThread::"
                            + thread
                            + ");"
                    );
                }
                else
                {
                    Line("  auto _value = " + call);
                    Line(continuation + "dotnative::HostThread::" + thread + ");");
                    Line(
                        "  return dotnative::Reader(_value, " + wire + ").Decode<" + result + ">();"
                    );
                }
                Line("}");
            }
            Line("} // namespace " + name);
        }
    }
}
