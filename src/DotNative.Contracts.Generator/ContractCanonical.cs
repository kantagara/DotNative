using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace DotNative.Contracts
{
    /// <summary>
    /// The canonical contract text (design section 9) and the hash derived from it. The text uses
    /// wire names and wire types only, so renaming C# members or reordering unrelated types never
    /// changes it.
    /// </summary>
    public static class ContractCanonical
    {
        public static string SpellKind(TypeKind kind) =>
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
                TypeKind.DateTime => "datetime",
                TypeKind.Duration => "duration",
                TypeKind.Guid => "guid",
                TypeKind.Uri => "uri",
                _ => throw new ArgumentOutOfRangeException(nameof(kind)),
            };

        public static string Spell(TypeRef type) =>
            type.Kind switch
            {
                TypeKind.Nullable => Spell(type.Element!) + "?",
                TypeKind.List => "list<" + Spell(type.Element!) + ">",
                TypeKind.Map => "map<" + Spell(type.Key!) + "," + Spell(type.Element!) + ">",
                TypeKind.Enum or TypeKind.Record => type.Name!,
                _ => SpellKind(type.Kind),
            };

        /// <summary>Quotes and escapes default-value text (only backslash, quote and control characters).</summary>
        private static string Quote(string text)
        {
            var builder = new StringBuilder("\"");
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
                    case '\n':
                        builder.Append("\\n");
                        break;
                    case '\r':
                        builder.Append("\\r");
                        break;
                    case '\t':
                        builder.Append("\\t");
                        break;
                    default:
                        if (c < ' ')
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

        private static string Field(string name, TypeRef type, DefaultValue? value) =>
            name + ":" + Spell(type) + (value is null ? "" : "=" + Quote(value.Text));

        public static string MethodLine(MethodModel method)
        {
            var builder = new StringBuilder("method ").Append(method.Wire);
            builder.Append(
                method.Kind switch
                {
                    MethodKind.Sync => " sync",
                    MethodKind.Async => " async",
                    _ => " stream",
                }
            );
            builder.Append(method.Thread == ThreadKind.Main ? " main" : " background");
            if (method.HasCancellation)
                builder.Append(" cancellable");
            builder
                .Append(" (")
                .Append(
                    string.Join(
                        ",",
                        method.Parameters.Select(p => Field(p.Wire, p.Type, p.Default))
                    )
                )
                .Append(")->")
                .Append(method.Result is null ? "void" : Spell(method.Result))
                .Append(" throws[")
                .Append(string.Join(",", method.Throws))
                .Append(']');
            return builder.ToString();
        }

        public static string DtoLine(DtoModel dto)
        {
            if (dto.Kind == DtoKind.Enum)
                return "enum "
                    + dto.Name
                    + ":"
                    + SpellKind(dto.Underlying)
                    + " {"
                    + string.Join(",", dto.EnumMembers.Select(m => m.Name + "=" + m.Value))
                    + "}";
            return "record "
                + dto.Name
                + (dto.IsStruct ? " struct" : " class")
                + " {"
                + string.Join(",", dto.Members.Select(m => Field(m.Wire, m.Type, m.Default)))
                + "}";
        }

        public static string ErrorLine(ErrorModel error) =>
            "error " + error.Code + " " + error.Name;

        private static IEnumerable<string> BlockLines(ContractModel contract)
        {
            yield return (
                contract.Direction == ContractDirection.Channel ? "channel " : "callback "
            )
                + contract.Name
                + " v"
                + contract.Version.ToString(CultureInfo.InvariantCulture);
            foreach (var method in contract.Methods)
                yield return MethodLine(method);
        }

        private static string Join(IEnumerable<string> lines) => string.Join("\n", lines) + "\n";

        /// <summary>The text the contract hash covers: generator, its block and referenced DTOs and errors.</summary>
        public static string ContractText(ContractModel contract)
        {
            var lines = new List<string> { "generator " + ContractGeneratorInfo.Version };
            lines.AddRange(BlockLines(contract));
            lines.AddRange(
                contract.Dtos.OrderBy(d => d.Name, StringComparer.Ordinal).Select(DtoLine)
            );
            lines.AddRange(
                contract.Errors.OrderBy(e => e.Code, StringComparer.Ordinal).Select(ErrorLine)
            );
            return Join(lines);
        }

        /// <summary>The text of every contract of a compilation, as documented in section 9.</summary>
        public static string Text(ContractSet set)
        {
            var lines = new List<string> { "generator " + ContractGeneratorInfo.Version };
            foreach (var contract in set.Contracts)
                lines.AddRange(BlockLines(contract));
            lines.AddRange(set.Dtos.Select(DtoLine));
            lines.AddRange(set.Errors.Select(ErrorLine));
            return Join(lines);
        }

        /// <summary>First 16 lowercase hex characters of the SHA-256 of the contract text.</summary>
        public static string Hash(string text)
        {
            using var sha = SHA256.Create();
            var digest = sha.ComputeHash(new UTF8Encoding(false).GetBytes(text));
            var builder = new StringBuilder(16);
            for (var i = 0; i < 8; i++)
                builder.Append(digest[i].ToString("x2", CultureInfo.InvariantCulture));
            return builder.ToString();
        }

        public static string Hash(ContractModel contract) => Hash(ContractText(contract));

        public static string Sha256Hex(string content)
        {
            using var sha = SHA256.Create();
            var digest = sha.ComputeHash(new UTF8Encoding(false).GetBytes(content));
            var builder = new StringBuilder(64);
            foreach (var b in digest)
                builder.Append(b.ToString("x2", CultureInfo.InvariantCulture));
            return builder.ToString();
        }
    }
}
