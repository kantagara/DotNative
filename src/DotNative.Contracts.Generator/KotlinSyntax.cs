using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace DotNative.Contracts
{
    /// <summary>
    /// Kotlin spellings used by <see cref="KotlinEmitter"/>: identifiers, string and default-value
    /// literals, type names and codec expressions. Pure functions, culture-invariant.
    /// </summary>
    public static class KotlinSyntax
    {
        /// <summary>Kotlin hard keywords; identifiers equal to one are written in backticks.</summary>
        private static readonly HashSet<string> HardKeywords = new HashSet<string>(
            StringComparer.Ordinal
        )
        {
            "as",
            "break",
            "class",
            "continue",
            "do",
            "else",
            "false",
            "for",
            "fun",
            "if",
            "in",
            "interface",
            "is",
            "null",
            "object",
            "package",
            "return",
            "super",
            "this",
            "throw",
            "true",
            "try",
            "typealias",
            "typeof",
            "val",
            "var",
            "when",
            "while",
        };

        public static bool IsHardKeyword(string name) => HardKeywords.Contains(name);

        /// <summary>
        /// A Kotlin identifier for a wire or C# name: characters that cannot appear in an identifier
        /// become '_', a leading digit gets a '_' prefix, hard keywords are wrapped in backticks.
        /// </summary>
        public static string Identifier(string name)
        {
            var builder = new StringBuilder(name.Length + 2);
            foreach (var c in name)
                builder.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
            if (builder.Length == 0 || char.IsDigit(builder[0]))
                builder.Insert(0, '_');
            var text = builder.ToString();
            if (text.All(c => c == '_'))
                text += "u";
            return HardKeywords.Contains(text) ? "`" + text + "`" : text;
        }

        private static readonly HashSet<string> EnumReserved = new(StringComparer.Ordinal)
        {
            "Unknown",
            "Companion",
        };

        /// <summary>
        /// The Kotlin names of an enum's members. A member that would collide with a generated member of
        /// the sealed interface (<c>Unknown</c>, <c>Companion</c>) gets a '_' suffix, repeated until it
        /// is unique among the members, like Swift's <c>unknown_</c>.
        /// </summary>
        public static IReadOnlyDictionary<string, string> EnumMemberNames(DtoModel dto)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var member in dto.EnumMembers)
            {
                var name = Identifier(member.Name);
                if (!EnumReserved.Contains(name))
                    used.Add(name);
            }
            foreach (var member in dto.EnumMembers)
            {
                var name = Identifier(member.Name);
                while (
                    EnumReserved.Contains(name)
                    || (name != Identifier(member.Name) && used.Contains(name))
                )
                    name += "_";
                used.Add(name);
                result[member.Name] = name;
            }
            return result;
        }

        /// <summary>A double-quoted Kotlin string literal: escapes backslash, quote, '$' and control characters.</summary>
        public static string StringLiteral(string text)
        {
            var builder = new StringBuilder(text.Length + 2).Append('"');
            foreach (var c in text)
            {
                switch (c)
                {
                    case '\\':
                        builder.Append("\\\\");
                        break;
                    case '"':
                        builder.Append("\\\"");
                        break;
                    case '$':
                        builder.Append("\\$");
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
                    case '\b':
                        builder.Append("\\b");
                        break;
                    default:
                        if (
                            c < ' '
                            || (c >= 0x7f && c <= 0x9f)
                            || c == 0x2028
                            || c == 0x2029
                            || char.IsSurrogate(c)
                        )
                            builder
                                .Append("\\u")
                                .Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else
                            builder.Append(c);
                        break;
                }
            }
            return builder.Append('"').ToString();
        }

        /// <summary>Decodes the C# string literal the parser stores as the text of a string default.</summary>
        public static string DecodeCSharpLiteral(string literal)
        {
            if (literal.Length < 2 || literal[0] != '"' || literal[literal.Length - 1] != '"')
                throw new ArgumentException("Not a C# string literal: " + literal, nameof(literal));
            var builder = new StringBuilder();
            var end = literal.Length - 1;
            for (var i = 1; i < end; i++)
            {
                var c = literal[i];
                if (c != '\\' || i + 1 >= end)
                {
                    builder.Append(c);
                    continue;
                }
                var next = literal[++i];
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
                    case 'u':
                        builder.Append((char)Hex(literal, i + 1, 4));
                        i += 4;
                        break;
                    case 'U':
                        builder.Append(char.ConvertFromUtf32(Hex(literal, i + 1, 8)));
                        i += 8;
                        break;
                    case 'x':
                        var digits = 0;
                        while (
                            digits < 4
                            && i + 1 + digits < end
                            && Uri.IsHexDigit(literal[i + 1 + digits])
                        )
                            digits++;
                        builder.Append((char)Hex(literal, i + 1, digits));
                        i += digits;
                        break;
                    default:
                        builder.Append(next);
                        break;
                }
            }
            return builder.ToString();
        }

        private static int Hex(string text, int start, int length) =>
            int.Parse(
                text.Substring(start, length),
                NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture
            );

        /// <summary>The ChannelCodecs/ChannelKeys member of a scalar kind.</summary>
        public static string CodecMember(TypeKind kind) =>
            kind switch
            {
                TypeKind.Bool => "bool",
                TypeKind.I8 => "i8",
                TypeKind.I16 => "i16",
                TypeKind.I32 => "i32",
                TypeKind.I64 => "i64",
                TypeKind.U8 => "u8",
                TypeKind.U16 => "u16",
                TypeKind.U32 => "u32",
                TypeKind.U64 => "u64",
                TypeKind.F32 => "f32",
                TypeKind.F64 => "f64",
                TypeKind.Decimal => "decimal",
                TypeKind.String => "string",
                TypeKind.Bytes => "bytes",
                TypeKind.DateTime => "dateTime",
                TypeKind.Duration => "duration",
                TypeKind.Guid => "uuid",
                TypeKind.Uri => "uri",
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a scalar."),
            };

        /// <summary>The Kotlin type of a contract type.</summary>
        public static string Type(TypeRef type) =>
            type.Kind switch
            {
                TypeKind.Bool => "Boolean",
                TypeKind.I8 => "Byte",
                TypeKind.I16 => "Short",
                TypeKind.I32 => "Int",
                TypeKind.I64 => "Long",
                TypeKind.U8 => "UByte",
                TypeKind.U16 => "UShort",
                TypeKind.U32 => "UInt",
                TypeKind.U64 => "ULong",
                TypeKind.F32 => "Float",
                TypeKind.F64 => "Double",
                TypeKind.Decimal => "BigDecimal",
                TypeKind.String => "String",
                TypeKind.Bytes => "ByteArray",
                TypeKind.DateTime => "ChannelDateTime",
                TypeKind.Duration => "ChannelDuration",
                TypeKind.Guid => "UUID",
                TypeKind.Uri => "URI",
                TypeKind.Enum or TypeKind.Record => Identifier(type.Name!),
                TypeKind.List => "List<" + Type(type.Element!) + ">",
                TypeKind.Map => "Map<" + Type(type.Key!) + ", " + Type(type.Element!) + ">",
                TypeKind.Nullable => Type(type.Element!) + "?",
                _ => throw new ArgumentOutOfRangeException(nameof(type)),
            };

        /// <summary>The codec expression of a contract type.</summary>
        public static string Codec(TypeRef type) =>
            type.Kind switch
            {
                TypeKind.Enum or TypeKind.Record => Identifier(type.Name! + "Codec"),
                TypeKind.List => "ChannelCodecs.list(" + Codec(type.Element!) + ")",
                TypeKind.Map => "ChannelCodecs.map(ChannelKeys."
                    + CodecMember(type.Key!.Kind)
                    + ", "
                    + Codec(type.Element!)
                    + ")",
                TypeKind.Nullable => "ChannelCodecs.nullable(" + Codec(type.Element!) + ")",
                _ => "ChannelCodecs." + CodecMember(type.Kind),
            };

        /// <summary>
        /// The type a parameter or member has in Kotlin. A non-nullable type whose declared default is
        /// <c>null</c> (a C# nullability annotation mistake the compiler only warns about) becomes
        /// nullable, which is what C# actually passes.
        /// </summary>
        public static TypeRef Effective(TypeRef type, DefaultValue? value) =>
            value is { Text: "null" } && type.Kind != TypeKind.Nullable
                ? new TypeRef(TypeKind.Nullable, type.Clr + "?", Element: type)
                : type;

        /// <summary>A Kotlin integer literal for <paramref name="text"/> (a C# integer's invariant text).</summary>
        public static string IntegerLiteral(TypeKind kind, string text)
        {
            switch (kind)
            {
                case TypeKind.I32:
                    return text == "-2147483648" ? "Int.MIN_VALUE" : text;
                case TypeKind.I64:
                    return text == "-9223372036854775808" ? "Long.MIN_VALUE" : text + "L";
                case TypeKind.U8:
                case TypeKind.U16:
                case TypeKind.U32:
                    return text + "u";
                case TypeKind.U64:
                    return text + "uL";
                default:
                    return text;
            }
        }

        private static string FloatLiteral(string text, bool single)
        {
            switch (text)
            {
                case "NaN":
                    return single ? "Float.NaN" : "Double.NaN";
                case "Infinity":
                    return single ? "Float.POSITIVE_INFINITY" : "Double.POSITIVE_INFINITY";
                case "-Infinity":
                    return single ? "Float.NEGATIVE_INFINITY" : "Double.NEGATIVE_INFINITY";
            }
            var plain = text.IndexOfAny(new[] { '.', 'E', 'e' }) >= 0 ? text : text + ".0";
            return plain + (single ? "f" : "");
        }

        /// <summary>A Kotlin literal for a signed 64-bit constant.</summary>
        public static string LongLiteral(long value, bool suffix) =>
            value == long.MinValue
                ? "Long.MIN_VALUE"
                : value.ToString(CultureInfo.InvariantCulture) + (suffix ? "L" : "");

        /// <summary>The wire (two's-complement) value of an enum member as a signed 64-bit integer.</summary>
        public static long EnumRaw(TypeKind underlying, string text) =>
            underlying == TypeKind.U64
                ? unchecked((long)ulong.Parse(text, CultureInfo.InvariantCulture))
                : long.Parse(text, CultureInfo.InvariantCulture);

        /// <summary>The Kotlin expression for a declared default of <paramref name="type"/>.</summary>
        public static string DefaultLiteral(
            TypeRef type,
            DefaultValue value,
            IReadOnlyDictionary<string, DtoModel> dtos
        )
        {
            if (value.Text == "null")
                return "null";
            if (value.Text == "default")
                return Zero(type, dtos, 0);
            var inner = type.Kind == TypeKind.Nullable ? type.Element! : type;
            switch (inner.Kind)
            {
                case TypeKind.Bool:
                    return value.Text;
                case TypeKind.I8:
                case TypeKind.I16:
                case TypeKind.I32:
                case TypeKind.I64:
                case TypeKind.U8:
                case TypeKind.U16:
                case TypeKind.U32:
                case TypeKind.U64:
                    return IntegerLiteral(inner.Kind, value.Text);
                case TypeKind.F32:
                    return FloatLiteral(value.Text, true);
                case TypeKind.F64:
                    return FloatLiteral(value.Text, false);
                case TypeKind.Decimal:
                    return "BigDecimal(" + StringLiteral(value.Text) + ")";
                case TypeKind.String:
                    return StringLiteral(DecodeCSharpLiteral(value.Text));
                case TypeKind.Enum:
                    var dot = value.Text.IndexOf('.');
                    var memberName = value.Text.Substring(dot + 1);
                    return Identifier(inner.Name!)
                        + "."
                        + (
                            dtos.TryGetValue(inner.Name!, out var enumDto)
                            && EnumMemberNames(enumDto).TryGetValue(memberName, out var renamed)
                                ? renamed
                                : Identifier(memberName)
                        );
                default:
                    throw new InvalidOperationException(
                        "No Kotlin literal for the default '" + value.Text + "' of " + inner.Clr
                    );
            }
        }

        /// <summary>The Kotlin value of C# <c>default(T)</c> for a non-nullable contract type.</summary>
        public static string Zero(
            TypeRef type,
            IReadOnlyDictionary<string, DtoModel> dtos,
            int depth
        )
        {
            switch (type.Kind)
            {
                case TypeKind.Nullable:
                    return "null";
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
                    return IntegerLiteral(type.Kind, "0");
                case TypeKind.F32:
                    return "0.0f";
                case TypeKind.F64:
                    return "0.0";
                case TypeKind.Decimal:
                    return "BigDecimal.ZERO";
                case TypeKind.String:
                    return "\"\"";
                case TypeKind.Bytes:
                    return "ByteArray(0)";
                case TypeKind.DateTime:
                    // 0001-01-01T00:00:00 as 100 ns ticks since the Unix epoch.
                    return "ChannelDateTime(-621355968000000000L)";
                case TypeKind.Duration:
                    return "ChannelDuration(0L)";
                case TypeKind.Guid:
                    return "UUID(0L, 0L)";
                case TypeKind.Uri:
                    return "URI(\"\")";
                case TypeKind.List:
                    return "emptyList()";
                case TypeKind.Map:
                    return "emptyMap()";
                case TypeKind.Enum:
                    return Identifier(type.Name!) + ".fromRaw(0L)";
                case TypeKind.Record:
                    if (depth > 6 || !dtos.TryGetValue(type.Name!, out var dto))
                        throw new InvalidOperationException(
                            "The default value of " + type.Name + " cannot be expressed in Kotlin."
                        );
                    if (dto.Members.Count == 0)
                        return Identifier(type.Name!) + "()";
                    return Identifier(type.Name!)
                        + "("
                        + string.Join(
                            ", ",
                            dto.Members.Select(m =>
                                Identifier(m.Wire) + " = " + Zero(m.Type, dtos, depth + 1)
                            )
                        )
                        + ")";
                default:
                    throw new ArgumentOutOfRangeException(nameof(type));
            }
        }
    }
}
