using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis.CSharp;

/// <summary>Low-level, blittable C bindings. Ownership and scheduling stay in the managed adapter.</summary>
internal static class CoreBindings
{
    public static string Generate(
        string header,
        string library,
        string namespaceName,
        string className
    )
    {
        if (!File.Exists(header))
            throw new InvalidOperationException($"Core header not found: {header}");
        if (string.IsNullOrWhiteSpace(library) || library.Any(char.IsControl))
            throw new InvalidOperationException(
                "Expected a non-empty native library name without control characters."
            );
        if (!namespaceName.Split('.').All(IsIdentifier) || !IsIdentifier(className))
            throw new InvalidOperationException("Expected a valid C# namespace and class name.");

        using var ast = Parse(Path.GetFullPath(header));
        var declarations = Children(ast.RootElement).Where(InHeader).ToArray();
        return new Emitter(declarations, className).Emit(library, namespaceName);
    }

    private static JsonDocument Parse(string path)
    {
        var info = new ProcessStartInfo("clang")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList =
            {
                "-x",
                "c-header",
                "-std=c11",
                "-fsyntax-only",
                "-Werror=strict-prototypes",
                "-Xclang",
                "-ast-dump=json",
                "--",
                path,
            },
        };
        try
        {
            using var process =
                Process.Start(info)
                ?? throw new InvalidOperationException("Could not start clang.");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(60_000))
            {
                process.Kill(entireProcessTree: true);
                throw new InvalidOperationException("clang timed out parsing the core header.");
            }
            var diagnostics = stderr.GetAwaiter().GetResult();
            var json = stdout.GetAwaiter().GetResult();
            if (process.ExitCode != 0)
                throw new InvalidOperationException(
                    $"clang rejected the core header: {diagnostics.Trim()}"
                );
            return JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 256 });
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new InvalidOperationException(
                "Cannot run clang. Install clang and add it to PATH.",
                ex
            );
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException(
                "Expected a JSON AST from clang. Check your clang version.",
                ex
            );
        }
    }

    // Clang omits repeated file names. Builtins have no source offset and
    // declarations from other headers carry an includedFrom location.
    private static bool InHeader(JsonElement d)
    {
        if (!d.TryGetProperty("loc", out var loc))
            return false;
        if (loc.TryGetProperty("expansionLoc", out var expansion))
            loc = expansion;
        return loc.TryGetProperty("offset", out _) && !loc.TryGetProperty("includedFrom", out _);
    }

    private static IEnumerable<JsonElement> Children(JsonElement node) =>
        node.TryGetProperty("inner", out var children) ? children.EnumerateArray() : [];

    private static string Property(JsonElement node, string key) =>
        node.TryGetProperty(key, out var value) ? value.GetString() ?? "" : "";

    private static string Kind(JsonElement node) => Property(node, "kind");

    private static string Name(JsonElement node) => Property(node, "name");

    private static string TypeOf(JsonElement node) =>
        Property(node.GetProperty("type"), "qualType");

    private static bool Flag(JsonElement node, string key) =>
        node.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;

    private static bool IsIdentifier(string name) =>
        SyntaxFacts.IsValidIdentifier(name) && SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None;

    private static string Identifier(string name)
    {
        if (
            SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None
            || SyntaxFacts.GetContextualKeywordKind(name) != SyntaxKind.None
        )
            return "@" + name;
        if (!IsIdentifier(name))
            throw new InvalidOperationException($"Unsupported or missing C identifier '{name}'.");
        return name;
    }

    private static InvalidOperationException Unsupported(JsonElement node, string reason) =>
        new($"Unsupported {reason} in core header ({Kind(node)} {Name(node)}).");

    private sealed class Emitter(JsonElement[] declarations, string className)
    {
        private readonly Dictionary<string, string> aliases = [];
        private readonly Dictionary<string, string> tags = [];
        private readonly HashSet<string> opaque = [];
        private readonly HashSet<string> members = [className];
        private readonly StringBuilder source = new();

        public string Emit(string library, string namespaceName)
        {
            source
                .AppendLine("// <auto-generated by dotnative core generate>")
                .AppendLine("using System.Runtime.InteropServices;")
                .AppendLine()
                .AppendLine($"namespace {namespaceName};")
                .AppendLine()
                .AppendLine($"internal static unsafe partial class {className}")
                .AppendLine("{");

            // Anonymous structs acquire their managed name from the typedef
            // referencing their declaration ID. Never emit clang's transient IDs.
            foreach (var d in declarations.Where(d => Kind(d) == "TypedefDecl"))
            {
                foreach (var child in Children(d))
                    if (child.TryGetProperty("ownedTagDecl", out var tag))
                        tags[Property(tag, "id")] = Name(d);
            }
            foreach (var d in declarations.Where(d => Kind(d) == "RecordDecl"))
            {
                string name = Tag(d);
                if (Property(d, "tagUsed") != "struct")
                    throw Unsupported(d, "union");
                if (Flag(d, "completeDefinition"))
                    aliases["struct " + name] = Identifier(name);
                else
                    opaque.Add("struct " + name);
            }
            opaque.ExceptWith(aliases.Keys);
            int methods = 0;
            foreach (var d in declarations)
            {
                switch (Kind(d))
                {
                    case "RecordDecl":
                        if (Flag(d, "completeDefinition"))
                            EmitRecord(d);
                        break;
                    case "TypedefDecl":
                        AddAlias(d);
                        break;
                    case "EnumDecl":
                        EmitConstants(d);
                        break;
                    case "FunctionDecl":
                        EmitFunction(d, library);
                        methods++;
                        break;
                    case "StaticAssertDecl":
                    case "EmptyDecl":
                        break;
                    default:
                        throw Unsupported(d, "top-level declaration");
                }
            }
            if (methods == 0)
                throw new InvalidOperationException(
                    "No exported C functions found in the core header."
                );
            return source.AppendLine("}").ToString().ReplaceLineEndings("\n");
        }

        private string Tag(JsonElement d) =>
            Name(d) != "" ? Name(d)
            : tags.TryGetValue(Property(d, "id"), out var tag) ? tag
            : throw Unsupported(d, "anonymous struct without typedef");

        private string Member(string name)
        {
            if (!members.Add(name))
                throw new InvalidOperationException($"Duplicate generated C# member '{name}'.");
            return Identifier(name);
        }

        private void EmitRecord(JsonElement record)
        {
            var name = Tag(record);
            source
                .AppendLine("    [StructLayout(LayoutKind.Sequential)]")
                .AppendLine($"    public struct {Member(name)}")
                .AppendLine("    {");
            int count = 0;
            foreach (var field in Children(record))
            {
                if (
                    Kind(field) != "FieldDecl"
                    || Flag(field, "isBitfield")
                    || Children(field).Any()
                )
                    throw Unsupported(field, "record attribute, bit field or nested declaration");
                if (Name(field) == name)
                    throw Unsupported(field, "field named like its struct");
                source.AppendLine(
                    $"        public {Map(TypeOf(field))} {Identifier(Name(field))};"
                );
                count++;
            }
            if (count == 0)
                throw Unsupported(record, "empty struct");
            source.AppendLine("    }").AppendLine();
        }

        private void EmitConstants(JsonElement d)
        {
            if (Name(d) != "")
                throw Unsupported(d, "named enum (use fixed-width integers for ABI types)");
            long next = 0;
            foreach (var item in Children(d))
            {
                if (Kind(item) != "EnumConstantDecl" || TypeOf(item) != "int")
                    throw Unsupported(item, "non-int enum constant");
                foreach (var expr in Children(item))
                    if (
                        !long.TryParse(
                            Property(expr, "value"),
                            CultureInfo.InvariantCulture,
                            out next
                        )
                    )
                        throw Unsupported(item, "enum initializer");
                if (next is < int.MinValue or > int.MaxValue)
                    throw Unsupported(item, "out-of-range constant");
                source.AppendLine(
                    $"    public const int {Member(Name(item))} = {next.ToString(CultureInfo.InvariantCulture)};"
                );
                next++;
            }
            source.AppendLine();
        }

        private void EmitFunction(JsonElement d, string library)
        {
            if (Flag(d, "variadic"))
                throw Unsupported(d, "variadic function");
            if (
                Property(d, "storageClass") == "static"
                || Flag(d, "inline")
                || TypeOf(d).Contains("__attribute__")
            )
                throw Unsupported(d, "static, inline or attributed function");
            // Only simple function signatures split cleanly at the first '('.
            // For instance int (*(void))(int) returns a pointer, not an int.
            var signature = TypeOf(d);
            int start = signature.IndexOf('(');
            if (start < 1 || signature.LastIndexOf('(') != start || !signature.EndsWith(')'))
                throw Unsupported(d, "nested declarator (use a callback typedef)");
            var result = Map(signature[..start]);
            var args = new List<string>();
            var names = Children(d).Select(Name).ToHashSet();
            foreach (var p in Children(d))
            {
                if (Kind(p) != "ParmVarDecl")
                    throw Unsupported(p, "function body or attribute");
                var name = Name(p);
                if (name.Length == 0)
                {
                    name = $"arg{args.Count}";
                    while (!names.Add(name))
                        name += "_";
                }
                args.Add($"{Map(TypeOf(p))} {Identifier(name)}");
            }
            var literal = SymbolDisplay.FormatLiteral(library, quote: true);
            source
                .AppendLine($"    [LibraryImport({literal})]")
                .AppendLine(
                    $"    public static partial {result} {Member(Name(d))}({string.Join(", ", args)});"
                )
                .AppendLine();
        }

        private void AddAlias(JsonElement d)
        {
            string type = TypeOf(d);
            if (opaque.Contains(type))
                opaque.Add(Name(d));
            else if (type.Contains('('))
            {
                // A pointer to a prototyped C function. In the clang AST the
                // result precedes the parameters, in C# it comes last.
                var node = Children(d).FirstOrDefault();
                if (node.ValueKind != JsonValueKind.Object || Kind(node) != "PointerType")
                    throw Unsupported(d, "callback typedef");
                node = Children(node).Single();
                while (Kind(node) == "ParenType")
                    node = Children(node).Single();
                if (
                    Kind(node) != "FunctionProtoType"
                    || Flag(node, "variadic")
                    || Property(node, "cc") != "cdecl"
                )
                    throw Unsupported(d, "callback prototype");
                var types = Children(node).Select(t => Map(TypeOf(t))).ToArray();
                aliases[Name(d)] =
                    $"delegate* unmanaged<{string.Join(", ", types.Skip(1).Append(types[0]))}>";
            }
            else
                aliases[Name(d)] = Map(type);
        }

        private string Map(string type)
        {
            string value = type.Trim();
            if (value.StartsWith("const ", StringComparison.Ordinal))
                value = value[6..];
            if (value.EndsWith('*'))
            {
                var target = value[..^1].TrimEnd();
                if (target == "char")
                    return "byte*";
                return target == "void" || opaque.Contains(target) ? "nint" : Map(target) + "*";
            }
            if (aliases.TryGetValue(value, out var alias))
                return alias;
            return value switch
            {
                "void" => "void",
                "unsigned char" or "uint8_t" => "byte",
                "signed char" or "int8_t" => "sbyte",
                "int16_t" or "short" => "short",
                "uint16_t" or "unsigned short" => "ushort",
                "int32_t" or "int" => "int",
                "uint32_t" or "unsigned int" => "uint",
                "int64_t" or "long long" => "long",
                "uint64_t" or "unsigned long long" => "ulong",
                "intptr_t" or "ptrdiff_t" => "nint",
                "uintptr_t" or "size_t" => "nuint",
                "float" or "double" => value,
                _ => throw new InvalidOperationException(
                    $"Unsupported C type '{type}'. Use fixed-width scalars, typedef structs or opaque pointers."
                ),
            };
        }
    }
}
