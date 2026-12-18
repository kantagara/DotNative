using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace DotNative.Contracts
{
    /// <summary>
    /// Emits Platform/iOS/&lt;Plugin&gt;.Contracts.g.swift and Platform/Mac/&lt;Plugin&gt;.Contracts.g.swift (identical content)
    /// for the directories that exist. The output shape is documented in design section 11.
    ///
    /// Formatting rules: two-space indentation, LF, no line wrapping (every statement is one line,
    /// except the fixed multi-line shapes of types, enums, errors and closures), declarations in
    /// the order DTOs/enums (ordinal by name), errors (by code), then contracts (by name, version).
    /// Identifiers are wire names with Swift keywords escaped by backticks; enum cases are the C#
    /// member name with a lower-case first letter.
    /// </summary>
    public sealed class SwiftEmitter : INativeEmitter
    {
        private static readonly string[] Directories = { "Platform/iOS", "Platform/Mac" };

        private static readonly HashSet<string> Keywords = new HashSet<string>(
            StringComparer.Ordinal
        )
        {
            "Any",
            "Self",
            "_",
            "as",
            "associatedtype",
            "await",
            "break",
            "case",
            "catch",
            "class",
            "continue",
            "default",
            "defer",
            "deinit",
            "do",
            "else",
            "enum",
            "extension",
            "fallthrough",
            "false",
            "fileprivate",
            "for",
            "func",
            "guard",
            "if",
            "import",
            "in",
            "init",
            "inout",
            "internal",
            "is",
            "let",
            "nil",
            "open",
            "operator",
            "precedencegroup",
            "private",
            "protocol",
            "public",
            "repeat",
            "rethrows",
            "return",
            "self",
            "static",
            "struct",
            "subscript",
            "super",
            "switch",
            "throw",
            "throws",
            "true",
            "try",
            "typealias",
            "var",
            "where",
            "while",
        };

        /// <summary>Names the generated members of enums and structs already use.</summary>
        private static readonly string[] ReservedMembers =
        {
            "unknown",
            "raw",
            "channelValue",
            "decode",
            "hashValue",
        };

        public string Name => "swift";

        public IReadOnlyList<GeneratedFile> Emit(ContractSet contracts, NativeEmitContext context)
        {
            var files = new List<GeneratedFile>();
            if (contracts.Contracts.Count == 0)
                return files;
            var existing = Directories.Where(context.DirectoryExists).ToList();
            if (existing.Count == 0)
                return files;
            var text = Render(contracts);
            foreach (var directory in existing)
                files.Add(new GeneratedFile(context.GeneratedPath(directory, "swift"), text));
            return files;
        }

        // ---- public helpers (unit-tested) -----------------------------------------------------

        /// <summary>A wire name as a Swift identifier: invalid characters become '_', keywords are backticked.</summary>
        public static string Identifier(string name) => Escape(Sanitize(name));

        /// <summary>An argument label: only 'inout' needs backticks there (var/let merely warn).</summary>
        public static string Label(string name) => name == "inout" ? "`inout`" : name;

        /// <summary>Backticks a Swift keyword; other names are returned unchanged.</summary>
        public static string Escape(string name) =>
            Keywords.Contains(name) ? "`" + name + "`" : name;

        /// <summary>A Swift string literal with ASCII-only output.</summary>
        public static string StringLiteral(string value)
        {
            var builder = new StringBuilder("\"");
            for (var i = 0; i < value.Length; i++)
            {
                var c = value[i];
                switch (c)
                {
                    case '\\':
                        builder.Append("\\\\");
                        break;
                    case '"':
                        builder.Append("\\\"");
                        break;
                    case '\n':
                        builder.Append("\\n");
                        break;
                    case '\r':
                        builder.Append("\\r");
                        break;
                    case '\t':
                        builder.Append("\\t");
                        break;
                    case '\0':
                        builder.Append("\\0");
                        break;
                    default:
                        if (c >= ' ' && c < 0x7F)
                        {
                            builder.Append(c);
                            break;
                        }
                        int codePoint;
                        if (
                            char.IsHighSurrogate(c)
                            && i + 1 < value.Length
                            && char.IsLowSurrogate(value[i + 1])
                        )
                        {
                            codePoint = char.ConvertToUtf32(c, value[i + 1]);
                            i++;
                        }
                        else if (char.IsSurrogate(c))
                            codePoint = 0xFFFD;
                        else
                            codePoint = c;
                        builder
                            .Append("\\u{")
                            .Append(codePoint.ToString("X", CultureInfo.InvariantCulture))
                            .Append('}');
                        break;
                }
            }
            return builder.Append('"').ToString();
        }

        /// <summary>The string a C# string literal (as produced for default values) denotes.</summary>
        public static string UnescapeCSharp(string literal)
        {
            var text = literal;
            if (text.Length >= 2 && text[0] == '"' && text[text.Length - 1] == '"')
                text = text.Substring(1, text.Length - 2);
            var builder = new StringBuilder();
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c != '\\' || i + 1 >= text.Length)
                {
                    builder.Append(c);
                    continue;
                }
                var next = text[++i];
                switch (next)
                {
                    case '0':
                        builder.Append('\0');
                        break;
                    case 'a':
                        builder.Append('\a');
                        break;
                    case 'b':
                        builder.Append('\b');
                        break;
                    case 'f':
                        builder.Append('\f');
                        break;
                    case 'n':
                        builder.Append('\n');
                        break;
                    case 'r':
                        builder.Append('\r');
                        break;
                    case 't':
                        builder.Append('\t');
                        break;
                    case 'v':
                        builder.Append('\v');
                        break;
                    case 'u' when Hex(text, i + 1, 4, out var u):
                        builder.Append(
                            char.ConvertFromUtf32(u < 0xD800 || u > 0xDFFF ? u : 0xFFFD)
                        );
                        i += 4;
                        break;
                    case 'U' when Hex(text, i + 1, 8, out var big):
                        builder.Append(char.ConvertFromUtf32(big));
                        i += 8;
                        break;
                    default:
                        builder.Append(next);
                        break;
                }
            }
            return builder.ToString();
        }

        private static bool Hex(string text, int start, int length, out int value)
        {
            value = 0;
            if (start + length > text.Length)
                return false;
            return int.TryParse(
                    text.Substring(start, length),
                    NumberStyles.AllowHexSpecifier,
                    CultureInfo.InvariantCulture,
                    out value
                )
                && value <= 0x10FFFF;
        }

        /// <summary>The Swift spelling of a contract type.</summary>
        public static string SwiftType(TypeRef type)
        {
            switch (type.Kind)
            {
                case TypeKind.Bool:
                    return "Bool";
                case TypeKind.I8:
                    return "Int8";
                case TypeKind.I16:
                    return "Int16";
                case TypeKind.I32:
                    return "Int32";
                case TypeKind.I64:
                    return "Int64";
                case TypeKind.U8:
                    return "UInt8";
                case TypeKind.U16:
                    return "UInt16";
                case TypeKind.U32:
                    return "UInt32";
                case TypeKind.U64:
                    return "UInt64";
                case TypeKind.F32:
                    return "Float";
                case TypeKind.F64:
                    return "Double";
                case TypeKind.Decimal:
                    return "Decimal";
                case TypeKind.String:
                    return "String";
                case TypeKind.Bytes:
                    return "Data";
                case TypeKind.DateTime:
                    return "ChannelDateTime";
                case TypeKind.Duration:
                    return "ChannelDuration";
                case TypeKind.Guid:
                    return "UUID";
                case TypeKind.Uri:
                    return "URL";
                case TypeKind.Enum:
                case TypeKind.Record:
                    return type.Name!;
                case TypeKind.List:
                    return "[" + SwiftType(type.Element!) + "]";
                case TypeKind.Map:
                    return "[" + SwiftType(type.Key!) + ": " + SwiftType(type.Element!) + "]";
                case TypeKind.Nullable:
                    return SwiftType(type.Element!) + "?";
                default:
                    throw new ArgumentOutOfRangeException(nameof(type));
            }
        }

        /// <summary>
        /// The Swift expression of a default value. <paramref name="dtos"/> resolves enum members and
        /// the zero values of 'default' records.
        /// </summary>
        public static string DefaultExpression(
            TypeRef type,
            DefaultValue value,
            IReadOnlyList<DtoModel> dtos
        )
        {
            var index = dtos.GroupBy(d => d.Name, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            return Default(type, value, index);
        }

        // ---- rendering ------------------------------------------------------------------------

        /// <summary>The complete Contracts.g.swift text.</summary>
        public static string Render(ContractSet set)
        {
            var dtos = set.Dtos.ToDictionary(d => d.Name, StringComparer.Ordinal);
            var w = new Writer();
            w.Line("// Generated by 'dotnative plugin generate'. Do not edit.");
            foreach (var contract in set.Contracts)
                w.Line(
                    "// contract "
                        + contract.Name
                        + " v"
                        + contract.Version.ToString(CultureInfo.InvariantCulture)
                        + " "
                        + contract.Hash
                );
            w.Line("import Foundation");

            if (set.Dtos.Count > 0)
            {
                w.Blank();
                w.Line("// MARK: Types");
                foreach (var dto in set.Dtos)
                {
                    w.Blank();
                    if (dto.Kind == DtoKind.Enum)
                        EmitEnum(w, dto);
                    else
                        EmitRecord(w, dto, dtos);
                }
            }
            if (set.Errors.Count > 0)
            {
                w.Blank();
                w.Line("// MARK: Errors");
                foreach (var error in set.Errors)
                {
                    w.Blank();
                    EmitError(w, error);
                }
            }
            foreach (var contract in set.Contracts)
            {
                w.Blank();
                w.Line(
                    "// MARK: "
                        + contract.Name
                        + " v"
                        + contract.Version.ToString(CultureInfo.InvariantCulture)
                );
                w.Blank();
                if (contract.Direction == ContractDirection.Channel)
                    Channel(w, contract, dtos);
                else
                    Host(w, contract, dtos);
            }
            return w.ToString();
        }

        private static string Sanitize(string name)
        {
            var builder = new StringBuilder();
            foreach (var c in name)
                builder.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
            if (builder.Length == 0)
                return "_empty";
            if (builder.Length == 1 && builder[0] == '_')
                return "_underscore";
            if (char.IsDigit(builder[0]))
                builder.Insert(0, '_');
            return builder.ToString();
        }

        private static string LowerFirst(string name) =>
            name.Length == 0 ? name : char.ToLowerInvariant(name[0]).ToString() + name.Substring(1);

        /// <summary>Unescaped, unique, collision-free names (the originals when nothing clashes).</summary>
        private static IReadOnlyList<string> Unique(IEnumerable<string> names)
        {
            var used = new HashSet<string>(ReservedMembers, StringComparer.Ordinal);
            var result = new List<string>();
            foreach (var name in names)
            {
                var candidate = name;
                while (!used.Add(candidate))
                    candidate += "_";
                result.Add(candidate);
            }
            return result;
        }

        private static IReadOnlyList<string> CaseNames(DtoModel dto) =>
            Unique(dto.EnumMembers.Select(m => Sanitize(LowerFirst(m.Name))));

        private static IReadOnlyList<string> MemberNames(DtoModel dto)
        {
            // Only the generated 'channelValue'/'decode' really clash for struct members.
            var used = new HashSet<string>(StringComparer.Ordinal)
            {
                "channelValue",
                "decode",
                "hashValue",
            };
            var result = new List<string>();
            foreach (var member in dto.Members)
            {
                var candidate = Sanitize(member.Wire);
                while (!used.Add(candidate))
                    candidate += "_";
                result.Add(candidate);
            }
            return result;
        }

        private static string RawLiteral(string text)
        {
            if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l))
                return l.ToString(CultureInfo.InvariantCulture);
            if (ulong.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var u))
                return unchecked((long)u).ToString(CultureInfo.InvariantCulture);
            return "0";
        }

        private static void EmitEnum(Writer w, DtoModel dto)
        {
            var names = CaseNames(dto);
            w.Line("enum " + dto.Name + ": Equatable {");
            w.In();
            foreach (var name in names)
                w.Line("case " + Escape(name));
            w.Line("case unknown(Int64)");
            w.Blank();
            w.Line("init(raw: Int64) {");
            w.In();
            w.Line("switch raw {");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < names.Count; i++)
            {
                var literal = RawLiteral(dto.EnumMembers[i].Value);
                if (seen.Add(literal))
                    w.Line("case " + literal + ": self = ." + Escape(names[i]));
            }
            w.Line("default: self = .unknown(raw)");
            w.Line("}");
            w.Out();
            w.Line("}");
            w.Line("var raw: Int64 {");
            w.In();
            w.Line("switch self {");
            for (var i = 0; i < names.Count; i++)
                w.Line(
                    "case ." + Escape(names[i]) + ": return " + RawLiteral(dto.EnumMembers[i].Value)
                );
            w.Line("case .unknown(let value): return value");
            w.Line("}");
            w.Out();
            w.Line("}");
            w.Out();
            w.Line("}");
            w.Line("extension " + dto.Name + ": ChannelValue {");
            w.In();
            w.Line("static func decode(_ reader: ChannelReader) throws -> " + dto.Name + " {");
            w.In();
            w.Line(
                dto.Name
                    + "(raw: Int64(truncatingIfNeeded: try "
                    + SwiftType(new TypeRef(dto.Underlying, ""))
                    + ".decode(reader)))"
            );
            w.Out();
            w.Line("}");
            w.Line("var channelValue: PluginValue { .integer(raw) }");
            w.Out();
            w.Line("}");
        }

        private static void EmitRecord(
            Writer w,
            DtoModel dto,
            IReadOnlyDictionary<string, DtoModel> dtos
        )
        {
            var names = MemberNames(dto);
            if (dto.Members.Count == 0)
                w.Line("struct " + dto.Name + ": Equatable {}");
            else
            {
                w.Line("struct " + dto.Name + ": Equatable {");
                w.In();
                for (var i = 0; i < names.Count; i++)
                {
                    var member = dto.Members[i];
                    w.Line(
                        "var "
                            + Escape(names[i])
                            + ": "
                            + SwiftType(member.Type)
                            + (
                                member.Default is null
                                    ? ""
                                    : " = " + Default(member.Type, member.Default, dtos)
                            )
                    );
                }
                w.Out();
                w.Line("}");
            }
            w.Line("extension " + dto.Name + ": ChannelValue {");
            w.In();
            w.Line("static func decode(_ reader: ChannelReader) throws -> " + dto.Name + " {");
            w.In();
            if (dto.Members.Count == 0)
                w.Line(dto.Name + "()");
            else
            {
                w.Line(dto.Name + "(");
                w.In();
                for (var i = 0; i < names.Count; i++)
                {
                    var member = dto.Members[i];
                    var read =
                        "try reader.read("
                        + SwiftType(member.Type)
                        + ".self, "
                        + StringLiteral(member.Wire)
                        + (
                            member.Default is null
                                ? ""
                                : ", default: " + Default(member.Type, member.Default, dtos)
                        )
                        + ")";
                    w.Line(Label(names[i]) + ": " + read + (i == names.Count - 1 ? ")" : ","));
                }
                w.Out();
            }
            w.Out();
            w.Line("}");
            w.Line("var channelValue: PluginValue {");
            w.In();
            if (dto.Members.Count == 0)
                w.Line(".map([:])");
            else
            {
                w.Line(".map([");
                w.In();
                for (var i = 0; i < names.Count; i++)
                    w.Line(
                        StringLiteral(dto.Members[i].Wire)
                            + ": "
                            + Escape(names[i])
                            + ".channelValue,"
                    );
                w.Out();
                w.Line("])");
            }
            w.Out();
            w.Line("}");
            w.Out();
            w.Line("}");
        }

        private static string ErrorTypeName(string name)
        {
            const string suffix = "Exception";
            if (name.EndsWith(suffix, StringComparison.Ordinal) && name.Length > suffix.Length)
                return name.Substring(0, name.Length - suffix.Length) + "Error";
            return name.EndsWith("Error", StringComparison.Ordinal) ? name : name + "Error";
        }

        private static void EmitError(Writer w, ErrorModel error)
        {
            w.Line("struct " + ErrorTypeName(error.Name) + ": NativeChannelError {");
            w.In();
            w.Line("let code = " + StringLiteral(error.Code));
            w.Line("let message: String");
            w.Line("var details: PluginValue");
            w.Line("init(_ message: String, details: PluginValue = .null) {");
            w.In();
            w.Line("self.message = message");
            w.Line("self.details = details");
            w.Out();
            w.Line("}");
            w.Out();
            w.Line("}");
        }

        // ---- defaults -------------------------------------------------------------------------

        private static string Default(
            TypeRef type,
            DefaultValue value,
            IReadOnlyDictionary<string, DtoModel> dtos
        )
        {
            var text = value.Text;
            if (type.Kind == TypeKind.Nullable)
                return text == "null" || text == "default"
                    ? "nil"
                    : Default(type.Element!, value, dtos);
            switch (type.Kind)
            {
                case TypeKind.Bool:
                case TypeKind.I8:
                case TypeKind.I16:
                case TypeKind.I32:
                case TypeKind.I64:
                case TypeKind.U8:
                case TypeKind.U16:
                case TypeKind.U32:
                case TypeKind.U64:
                    return text;
                case TypeKind.F32:
                case TypeKind.F64:
                {
                    var name = type.Kind == TypeKind.F32 ? "Float" : "Double";
                    if (text == "NaN")
                        return name + ".nan";
                    if (text == "Infinity")
                        return name + ".infinity";
                    if (text == "-Infinity")
                        return "-" + name + ".infinity";
                    return text;
                }
                case TypeKind.Decimal:
                    return "Decimal(string: " + StringLiteral(text) + ")!";
                case TypeKind.String:
                    return text.Length > 0 && text[0] == '"'
                        ? StringLiteral(UnescapeCSharp(text))
                        : Zero(type, dtos, 0);
                case TypeKind.Enum:
                {
                    var dot = text.LastIndexOf('.');
                    var member = dot < 0 ? text : text.Substring(dot + 1);
                    if (dtos.TryGetValue(type.Name!, out var dto))
                    {
                        var names = CaseNames(dto);
                        for (var i = 0; i < dto.EnumMembers.Count; i++)
                            if (dto.EnumMembers[i].Name == member)
                                return "." + Escape(names[i]);
                    }
                    return "." + Identifier(LowerFirst(member));
                }
                default:
                    return Zero(type, dtos, 0);
            }
        }

        /// <summary>The value C# gives 'default(T)' (empty for reference-like types, which Swift cannot hold as nil).</summary>
        private static string Zero(
            TypeRef type,
            IReadOnlyDictionary<string, DtoModel> dtos,
            int depth
        )
        {
            switch (type.Kind)
            {
                case TypeKind.Bool:
                    return "false";
                case TypeKind.I8:
                case TypeKind.I16:
                case TypeKind.I32:
                case TypeKind.I64:
                case TypeKind.U8:
                case TypeKind.U16:
                case TypeKind.U32:
                case TypeKind.U64:
                case TypeKind.F32:
                case TypeKind.F64:
                    return "0";
                case TypeKind.Decimal:
                    return "Decimal(0)";
                case TypeKind.String:
                    return "\"\"";
                case TypeKind.Bytes:
                    return "Data()";
                case TypeKind.DateTime:
                    return "ChannelDateTime(ticks: 0)";
                case TypeKind.Duration:
                    return "ChannelDuration(ticks: 0)";
                case TypeKind.Guid:
                    return "UUID(uuid: (0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0))";
                case TypeKind.Uri:
                    return "URL(string: \"about:blank\")!";
                case TypeKind.Enum:
                    return type.Name + "(raw: 0)";
                case TypeKind.List:
                    return "[]";
                case TypeKind.Map:
                    return "[:]";
                case TypeKind.Nullable:
                    return "nil";
                case TypeKind.Record:
                {
                    if (depth > 4 || !dtos.TryGetValue(type.Name!, out var dto))
                        return "fatalError(\"no default value for " + type.Name + "\")";
                    var names = MemberNames(dto);
                    var parts = new List<string>();
                    for (var i = 0; i < names.Count; i++)
                        parts.Add(
                            Label(names[i]) + ": " + Zero(dto.Members[i].Type, dtos, depth + 1)
                        );
                    return type.Name + "(" + string.Join(", ", parts) + ")";
                }
                default:
                    throw new ArgumentOutOfRangeException(nameof(type));
            }
        }

        // ---- contracts ------------------------------------------------------------------------

        private static readonly HashSet<string> GlueNames = new HashSet<string>(
            StringComparer.Ordinal
        )
        {
            "_impl",
            "_channel",
            "_arguments",
            "_reply",
            "_args",
            "_result",
            "_sink",
            "_value",
        };

        private sealed class Slot
        {
            public Slot(ParameterModel parameter)
            {
                Parameter = parameter;
                var name = Sanitize(parameter.Wire);
                Label = SwiftEmitter.Label(name);
                var local = name;
                while (GlueNames.Contains(local))
                    local += "_";
                Renamed = local != name;
                Local = Escape(local);
            }

            public ParameterModel Parameter { get; }

            /// <summary>The argument label used by the protocol, the glue calls and the host functions.</summary>
            public string Label { get; }

            /// <summary>True when the local differs from the label to avoid a glue name.</summary>
            public bool Renamed { get; }

            /// <summary>The local variable (escaped keyword, never a glue name).</summary>
            public string Local { get; }
        }

        private static List<Slot> Slots(MethodModel method) =>
            method.Parameters.Select(p => new Slot(p)).ToList();

        private static string MethodName(MethodModel method) => Identifier(method.Wire);

        private static string SinkName(List<Slot> slots)
        {
            var name = "sink";
            while (slots.Any(s => s.Local == name || s.Label == name))
                name += "_";
            return name;
        }

        private static string ContractLine(ContractModel contract) =>
            "ChannelContract(name: "
            + StringLiteral(contract.Name)
            + ", version: "
            + contract.Version.ToString(CultureInfo.InvariantCulture)
            + ", hash: "
            + StringLiteral(contract.Hash)
            + ")";

        private static string Signature(
            MethodModel method,
            List<Slot> slots,
            bool includeDefaults,
            IReadOnlyDictionary<string, DtoModel> dtos,
            bool nonisolated
        )
        {
            var parameters = slots
                .Select(s =>
                    s.Label
                    + (includeDefaults && s.Renamed ? " " + s.Local : "")
                    + ": "
                    + SwiftType(s.Parameter.Type)
                    + (
                        includeDefaults && s.Parameter.Default is not null
                            ? " = " + Default(s.Parameter.Type, s.Parameter.Default, dtos)
                            : ""
                    )
                )
                .ToList();
            if (method.Kind == MethodKind.Stream)
                parameters.Add(
                    SinkName(slots) + ": NativeStreamSink<" + SwiftType(method.Result!) + ">"
                );
            var text =
                (nonisolated ? "nonisolated " : "")
                + "func "
                + MethodName(method)
                + "("
                + string.Join(", ", parameters)
                + ")";
            if (method.Kind == MethodKind.Async)
                text += " async";
            text += " throws";
            if (method.Kind == MethodKind.Stream)
                text += " -> NativeStreamCancellation";
            else if (method.Result is not null)
                text += " -> " + SwiftType(method.Result);
            return text;
        }

        private static void Channel(
            Writer w,
            ContractModel contract,
            IReadOnlyDictionary<string, DtoModel> dtos
        )
        {
            var name = Escape(Sanitize(contract.BaseName));
            w.Line("@MainActor protocol " + name + ": AnyObject {");
            w.In();
            foreach (var method in contract.Methods)
                w.Line(
                    Signature(
                        method,
                        Slots(method),
                        false,
                        dtos,
                        method.Thread == ThreadKind.Background
                    )
                );
            w.Out();
            w.Line("}");
            w.Blank();
            w.Line("enum " + name + "Channel {");
            w.In();
            w.Line("static let contract = " + ContractLine(contract));
            w.Blank();
            w.Line("@MainActor static func register(_ implementation: " + name + ") {");
            w.In();
            if (contract.Methods.Count == 0)
                w.Line("_ = implementation");
            else
                w.Line("let _impl = implementation");
            if (contract.Methods.Any(m => m.Kind != MethodKind.Stream))
                w.Line(
                    "let _channel = NativeChannels.channel(contract.name, version: contract.version)"
                );
            w.Line("ChannelMeta.register(contract)");
            foreach (var method in contract.Methods)
                ChannelMethod(w, method, dtos);
            w.Out();
            w.Line("}");
            w.Out();
            w.Line("}");
        }

        private static string Call(MethodModel method, List<Slot> slots, string? sink)
        {
            var arguments = slots.Select(s => s.Label + ": " + s.Local).ToList();
            if (sink is not null)
                arguments.Add(sink + ": _sink");
            return "_impl." + MethodName(method) + "(" + string.Join(", ", arguments) + ")";
        }

        private static void Reads(
            Writer w,
            MethodModel method,
            List<Slot> slots,
            IReadOnlyDictionary<string, DtoModel> dtos
        )
        {
            w.Line(
                "let _args = ChannelReader.arguments(_arguments, method: "
                    + StringLiteral(method.Wire)
                    + ")"
            );
            if (slots.Count == 0)
                w.Line("_ = _args");
            foreach (var slot in slots)
            {
                var parameter = slot.Parameter;
                w.Line(
                    "let "
                        + slot.Local
                        + " = try _args.read("
                        + SwiftType(parameter.Type)
                        + ".self, "
                        + StringLiteral(parameter.Wire)
                        + (
                            parameter.Default is null
                                ? ""
                                : ", default: " + Default(parameter.Type, parameter.Default, dtos)
                        )
                        + ")"
                );
            }
        }

        private static void ChannelMethod(
            Writer w,
            MethodModel method,
            IReadOnlyDictionary<string, DtoModel> dtos
        )
        {
            var slots = Slots(method);
            var wire = StringLiteral(method.Wire);
            if (method.Kind == MethodKind.Stream)
            {
                w.Line(
                    "ChannelStream.register(contract, method: "
                        + wire
                        + ", of: "
                        + SwiftType(method.Result!)
                        + ".self) { _arguments, _sink in"
                );
                w.In();
                Reads(w, method, slots, dtos);
                w.Line("return try " + Call(method, slots, SinkName(slots)));
                w.Out();
                w.Line("}");
                return;
            }
            w.Line("_channel.handle(" + wire + ") { _arguments, _reply in");
            w.In();
            if (method.Kind == MethodKind.Sync)
            {
                w.Line("ChannelCall.sync(_reply) {");
                w.In();
                Reads(w, method, slots, dtos);
                if (method.Result is null)
                {
                    w.Line("try " + Call(method, slots, null));
                    w.Line("return .null");
                }
                else
                    w.Line("return try " + Call(method, slots, null) + ".channelValue");
            }
            else
            {
                w.Line(
                    method.Thread == ThreadKind.Background
                        ? "ChannelCall.background(_reply) {"
                        : "ChannelCall.async(_reply) {"
                );
                w.In();
                Reads(w, method, slots, dtos);
                if (method.Result is null)
                {
                    w.Line("return {");
                    w.In();
                    w.Line("try await " + Call(method, slots, null));
                    w.Line("return .null");
                    w.Out();
                    w.Line("}");
                }
                else
                    w.Line("return { try await " + Call(method, slots, null) + ".channelValue }");
            }
            w.Out();
            w.Line("}");
            w.Out();
            w.Line("}");
        }

        private static void Host(
            Writer w,
            ContractModel contract,
            IReadOnlyDictionary<string, DtoModel> dtos
        )
        {
            var name = Escape(Sanitize(contract.BaseName));
            w.Line("enum " + name + " {");
            w.In();
            w.Line("static let contract = " + ContractLine(contract));
            foreach (var method in contract.Methods)
            {
                if (method.Kind == MethodKind.Stream)
                    continue;
                var slots = Slots(method);
                var contractRef = slots.Any(s => s.Local == "contract")
                    ? name + ".contract"
                    : "contract";
                w.Blank();
                w.Line(
                    Signature(method, slots, true, dtos, false).Replace("func ", "static func ")
                        + " {"
                );
                w.In();
                var arguments =
                    slots.Count == 0
                        ? "[:]"
                        : "["
                            + string.Join(
                                ", ",
                                slots.Select(s =>
                                    StringLiteral(s.Parameter.Wire)
                                    + ": "
                                    + s.Local
                                    + ".channelValue"
                                )
                            )
                            + "]";
                var wire = StringLiteral(method.Wire);
                var prefix = method.Result is null ? "_ = try " : "let _value = try ";
                if (method.Kind == MethodKind.Sync)
                    w.Line(
                        prefix
                            + "HostCall.invoke("
                            + contractRef
                            + ", "
                            + wire
                            + ", "
                            + arguments
                            + ", thread: "
                            + (method.Thread == ThreadKind.Background ? ".any" : ".main")
                            + ")"
                    );
                else
                    w.Line(
                        prefix
                            + "await HostCall.invokeAsync("
                            + contractRef
                            + ", "
                            + wire
                            + ", "
                            + arguments
                            + ")"
                    );
                if (method.Result is not null)
                    w.Line(
                        "return try "
                            + SwiftType(method.Result)
                            + ".decode(ChannelReader(_value, path: "
                            + wire
                            + "))"
                    );
                w.Out();
                w.Line("}");
            }
            w.Out();
            w.Line("}");
        }

        private sealed class Writer
        {
            private readonly StringBuilder _text = new StringBuilder();
            private int _indent;

            public void Line(string text)
            {
                _text.Append(' ', _indent * 2).Append(text).Append('\n');
            }

            public void Blank() => _text.Append('\n');

            public void In() => _indent++;

            public void Out() => _indent--;

            public override string ToString() => _text.ToString();
        }
    }
}
