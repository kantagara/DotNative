using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace DotNative.Contracts
{
    public sealed record EmittedSource(string HintName, string Text);

    /// <summary>Emits the C# half of the contracts (design section 8): clients, DI, dispatchers, codecs, errors.</summary>
    public static class CSharpEmitter
    {
        private const string Rt = "global::DotNative.Plugins.";
        private const string Cv = "global::DotNative.Plugins.ContractValue.";
        private const string ObjectMap =
            "global::System.Collections.Generic.Dictionary<string, object?>";
        private const string Ordinal = "global::System.StringComparer.Ordinal";

        /// <summary>The per-assembly codec class name, for example "MyPlugin_ContractCodec".</summary>
        public static string CodecName(string assemblyName)
        {
            var builder = new StringBuilder();
            foreach (var c in assemblyName)
                builder.Append(char.IsLetterOrDigit(c) ? c : '_');
            if (builder.Length == 0 || char.IsDigit(builder[0]))
                builder.Insert(0, '_');
            return builder.Append("ContractCodec").ToString();
        }

        public static IReadOnlyList<EmittedSource> Emit(
            AnalysisResult analysis,
            string assemblyName,
            bool dependencyInjection
        )
        {
            var sources = new List<EmittedSource>();
            var context = new Context(
                analysis.Set.Dtos.ToDictionary(d => d.Name, StringComparer.Ordinal),
                "global::" + CodecNamespace + "." + CodecName(assemblyName)
            );
            foreach (var contract in analysis.Set.Contracts)
            {
                var w = new Writer();
                Preamble(w, contract.Namespace);
                if (contract.Direction == ContractDirection.Channel)
                    EmitChannel(w, contract, context, dependencyInjection);
                else
                    EmitCallback(w, contract, context);
                sources.Add(new EmittedSource(HintName(contract), w.ToString()));
            }
            if (analysis.Set.Dtos.Any(d => d.Kind == DtoKind.Record))
            {
                var w = new Writer();
                Preamble(w, CodecNamespace);
                EmitCodec(w, analysis.Set.Dtos, context, CodecName(assemblyName));
                sources.Add(new EmittedSource(CodecName(assemblyName) + ".g.cs", w.ToString()));
            }
            foreach (
                var group in analysis
                    .Errors.GroupBy(e => e.Namespace)
                    .OrderBy(g => g.Key, StringComparer.Ordinal)
            )
            {
                var w = new Writer();
                Preamble(w, group.Key);
                foreach (var error in group.OrderBy(e => e.Name, StringComparer.Ordinal))
                {
                    w.Line("partial class " + error.Name);
                    w.Open();
                    w.Line("public const string ErrorCode = " + Literal(error.Code) + ";");
                    w.Line(
                        "public "
                            + error.Name
                            + "(string message, object? details = null) : base(ErrorCode, message, details) { }"
                    );
                    w.Close();
                }
                sources.Add(
                    new EmittedSource(
                        "NativeErrors." + (group.Key.Length == 0 ? "Global" : group.Key) + ".g.cs",
                        w.ToString()
                    )
                );
            }
            return sources;
        }

        private const string CodecNamespace = "DotNative.Plugins.Generated";

        private static string HintName(ContractModel contract)
        {
            var builder = new StringBuilder();
            foreach (var c in contract.Clr.Replace("global::", ""))
                builder.Append(char.IsLetterOrDigit(c) || c == '.' ? c : '_');
            return builder.Append(".g.cs").ToString();
        }

        private sealed class Context
        {
            public Context(IReadOnlyDictionary<string, DtoModel> dtos, string codec)
            {
                Dtos = dtos;
                Codec = codec;
            }

            public IReadOnlyDictionary<string, DtoModel> Dtos { get; }

            public string Codec { get; }
        }

        private sealed class Writer
        {
            private readonly StringBuilder _text = new();
            private int _indent;

            public void Line(string text = "")
            {
                if (text.Length > 0)
                    _text.Append(' ', _indent * 4).Append(text);
                _text.Append('\n');
            }

            public void Open(string text = "")
            {
                if (text.Length > 0)
                    Line(text);
                Line("{");
                _indent++;
            }

            public void Close()
            {
                _indent--;
                Line("}");
            }

            public override string ToString() => _text.ToString();
        }

        private static void Preamble(Writer w, string @namespace)
        {
            w.Line("// <auto-generated/>");
            w.Line(
                "// Generated by DotNative.Contracts.Generator (generator "
                    + ContractGeneratorInfo.Version.ToString(CultureInfo.InvariantCulture)
                    + "). Do not edit."
            );
            w.Line("#nullable enable");
            w.Line("#pragma warning disable CS1591");
            w.Line();
            if (@namespace.Length > 0)
            {
                w.Line("namespace " + @namespace + ";");
                w.Line();
            }
        }

        private static string Literal(string text) =>
            Microsoft.CodeAnalysis.CSharp.SymbolDisplay.FormatLiteral(text, true);

        private static string Id(string name) => ContractParser.Escape(name);

        // ---- value expressions ------------------------------------------------------------------

        private static string PrimitiveName(TypeKind kind) =>
            kind switch
            {
                TypeKind.Bool => "Bool",
                TypeKind.I8 => "I8",
                TypeKind.I16 => "I16",
                TypeKind.I32 => "I32",
                TypeKind.I64 => "I64",
                TypeKind.U8 => "U8",
                TypeKind.U16 => "U16",
                TypeKind.U32 => "U32",
                TypeKind.U64 => "U64",
                TypeKind.F32 => "F32",
                TypeKind.F64 => "F64",
                TypeKind.Decimal => "Decimal",
                TypeKind.String => "String",
                TypeKind.Bytes => "Bytes",
                TypeKind.DateTime => "DateTime",
                TypeKind.Duration => "Duration",
                TypeKind.Guid => "Guid",
                TypeKind.Uri => "Uri",
                _ => throw new ArgumentOutOfRangeException(nameof(kind)),
            };

        private static string Keyword(TypeKind kind) =>
            kind switch
            {
                TypeKind.I8 => "sbyte",
                TypeKind.I16 => "short",
                TypeKind.I32 => "int",
                TypeKind.I64 => "long",
                TypeKind.U8 => "byte",
                TypeKind.U16 => "ushort",
                TypeKind.U32 => "uint",
                TypeKind.U64 => "ulong",
                _ => throw new ArgumentOutOfRangeException(nameof(kind)),
            };

        /// <summary>An expression reading <paramref name="value"/> (an identifier) as the CLR type of <paramref name="type"/>.</summary>
        private static string Read(
            TypeRef type,
            string value,
            string path,
            int depth,
            Context context
        )
        {
            switch (type.Kind)
            {
                case TypeKind.Bytes:
                    return Cv
                        + (
                            type.Shape == CollectionShape.ReadOnlyMemory
                                ? "ReadMemory"
                                : "ReadBytes"
                        )
                        + "("
                        + value
                        + ", "
                        + path
                        + ")";
                case TypeKind.Enum:
                    return "("
                        + type.Clr
                        + ")"
                        + Cv
                        + "Read"
                        + PrimitiveName(context.Dtos[type.Name!].Underlying)
                        + "("
                        + value
                        + ", "
                        + path
                        + ")";
                case TypeKind.Record:
                    return context.Codec + ".Read" + type.Name + "(" + value + ", " + path + ")";
                case TypeKind.Nullable:
                    return "("
                        + value
                        + " is null ? default("
                        + type.Clr
                        + ") : "
                        + Read(type.Element!, value, path, depth, context)
                        + ")";
                case TypeKind.List:
                {
                    var (v, p) = Names(depth + 1);
                    var inner = Read(type.Element!, v, p, depth + 1, context);
                    return Cv
                        + (type.Shape == CollectionShape.Array ? "ReadArray<" : "ReadList<")
                        + type.Element!.Clr
                        + ">("
                        + value
                        + ", "
                        + path
                        + ", static ("
                        + v
                        + ", "
                        + p
                        + ") => "
                        + inner
                        + ")";
                }
                case TypeKind.Map:
                {
                    var (v, p) = Names(depth + 1);
                    var inner = Read(type.Element!, v, p, depth + 1, context);
                    return type.Key!.Kind == TypeKind.String
                        ? Cv
                            + "ReadStringMap<"
                            + type.Element!.Clr
                            + ">("
                            + value
                            + ", "
                            + path
                            + ", static ("
                            + v
                            + ", "
                            + p
                            + ") => "
                            + inner
                            + ")"
                        : Cv
                            + "ReadMap<"
                            + type.Key.Clr
                            + ", "
                            + type.Element!.Clr
                            + ">("
                            + value
                            + ", "
                            + path
                            + ", "
                            + Cv
                            + "ReadKey"
                            + PrimitiveName(type.Key.Kind)
                            + ", static ("
                            + v
                            + ", "
                            + p
                            + ") => "
                            + inner
                            + ")";
                }
                default:
                    return Cv + "Read" + PrimitiveName(type.Kind) + "(" + value + ", " + path + ")";
            }
        }

        private static (string Value, string Path) Names(int depth) =>
            (
                "v" + depth.ToString(CultureInfo.InvariantCulture),
                "p" + depth.ToString(CultureInfo.InvariantCulture)
            );

        /// <summary>An expression converting <paramref name="value"/> to a codec object tree.</summary>
        private static string Write(TypeRef type, string value, int depth, Context context)
        {
            switch (type.Kind)
            {
                case TypeKind.Bytes:
                    return Cv
                        + (
                            type.Shape == CollectionShape.ReadOnlyMemory
                                ? "WriteMemory"
                                : "WriteBytes"
                        )
                        + "("
                        + value
                        + ")";
                case TypeKind.Enum:
                {
                    var underlying = context.Dtos[type.Name!].Underlying;
                    return Cv
                        + "Write"
                        + PrimitiveName(underlying)
                        + "(("
                        + Keyword(underlying)
                        + ")"
                        + value
                        + ")";
                }
                case TypeKind.Record:
                    return context.Codec + ".Write" + type.Name + "(" + value + ")";
                case TypeKind.Nullable:
                    return type.IsValueType
                        ? "("
                            + value
                            + ".HasValue ? "
                            + Write(type.Element!, value + ".Value", depth, context)
                            + " : null)"
                        : "("
                            + value
                            + " is null ? null : "
                            + Write(type.Element!, value, depth, context)
                            + ")";
                case TypeKind.List:
                {
                    var item = "e" + (depth + 1).ToString(CultureInfo.InvariantCulture);
                    return Cv
                        + "WriteList<"
                        + type.Element!.Clr
                        + ">("
                        + value
                        + ", static "
                        + item
                        + " => "
                        + Write(type.Element, item, depth + 1, context)
                        + ")";
                }
                case TypeKind.Map:
                {
                    var item = "e" + (depth + 1).ToString(CultureInfo.InvariantCulture);
                    return type.Key!.Kind == TypeKind.String
                        ? Cv
                            + "WriteStringMap<"
                            + type.Element!.Clr
                            + ">("
                            + value
                            + ", static "
                            + item
                            + " => "
                            + Write(type.Element, item, depth + 1, context)
                            + ")"
                        : Cv
                            + "WriteMap<"
                            + type.Key.Clr
                            + ", "
                            + type.Element!.Clr
                            + ">("
                            + value
                            + ", "
                            + Cv
                            + "WriteKey"
                            + PrimitiveName(type.Key.Kind)
                            + ", static "
                            + item
                            + " => "
                            + Write(type.Element, item, depth + 1, context)
                            + ")";
                }
                default:
                    return Cv + "Write" + PrimitiveName(type.Kind) + "(" + value + ")";
            }
        }

        // ---- codec -------------------------------------------------------------------------------

        private static void EmitCodec(
            Writer w,
            IReadOnlyList<DtoModel> dtos,
            Context context,
            string name
        )
        {
            w.Open("internal static class " + name);
            var first = true;
            foreach (var dto in dtos.Where(d => d.Kind == DtoKind.Record))
            {
                if (!first)
                    w.Line();
                first = false;
                w.Open(
                    "internal static "
                        + dto.Clr
                        + " Read"
                        + dto.Name
                        + "(object? value, string path)"
                );
                w.Line("var map = " + Cv + "ReadRecord(value, path);");
                for (var i = 0; i < dto.Members.Count; i++)
                {
                    var member = dto.Members[i];
                    var local = "m" + i.ToString(CultureInfo.InvariantCulture);
                    var raw = "raw" + i.ToString(CultureInfo.InvariantCulture);
                    var wire = Literal(member.Wire);
                    var memberPath = Cv + "Child(path, " + wire + ")";
                    var optional =
                        member.Default is not null || member.Type.Kind == TypeKind.Nullable;
                    if (!optional)
                        w.Line(
                            member.Type.Clr
                                + " "
                                + local
                                + " = "
                                + Read(
                                    member.Type,
                                    Cv + "RequiredMember(map, " + wire + ", path)",
                                    memberPath,
                                    0,
                                    context
                                )
                                + ";"
                        );
                    else
                    {
                        var missing = member.Default?.Code ?? "default(" + member.Type.Clr + ")";
                        w.Line(
                            member.Type.Clr
                                + " "
                                + local
                                + " = map.TryGetValue("
                                + wire
                                + ", out var "
                                + raw
                                + ") ? "
                                + Read(member.Type, raw, memberPath, 0, context)
                                + " : "
                                + missing
                                + ";"
                        );
                    }
                }
                w.Line(
                    "return new "
                        + dto.Clr
                        + "("
                        + string.Join(
                            ", ",
                            dto.Members.Select(
                                (_, i) => "m" + i.ToString(CultureInfo.InvariantCulture)
                            )
                        )
                        + ");"
                );
                w.Close();
                w.Line();
                w.Open("internal static object Write" + dto.Name + "(" + dto.Clr + " value)");
                w.Line(
                    "var map = new "
                        + ObjectMap
                        + "("
                        + dto.Members.Count.ToString(CultureInfo.InvariantCulture)
                        + ", "
                        + Ordinal
                        + ");"
                );
                foreach (var member in dto.Members)
                    w.Line(
                        "map["
                            + Literal(member.Wire)
                            + "] = "
                            + Write(member.Type, "value." + Id(member.Property), 0, context)
                            + ";"
                    );
                w.Line("return map;");
                w.Close();
            }
            w.Close();
        }

        // ---- channel client ---------------------------------------------------------------------

        private static string ParameterList(MethodModel method, bool iterator)
        {
            var parts = method.Parameters.Select(p => p.Type.Clr + " " + Id(p.Name)).ToList();
            if (method.CancellationName is { } token)
                parts.Add(
                    (
                        iterator
                            ? "[global::System.Runtime.CompilerServices.EnumeratorCancellation] "
                            : ""
                    )
                        + "global::System.Threading.CancellationToken "
                        + Id(token)
                );
            return string.Join(", ", parts);
        }

        private static void ArgumentsBlock(Writer w, MethodModel method, Context context)
        {
            if (method.Parameters.Count == 0)
                return;
            w.Line(
                "var arguments_ = new "
                    + ObjectMap
                    + "("
                    + method.Parameters.Count.ToString(CultureInfo.InvariantCulture)
                    + ", "
                    + Ordinal
                    + ");"
            );
            foreach (var parameter in method.Parameters)
                w.Line(
                    "arguments_["
                        + Literal(parameter.Wire)
                        + "] = "
                        + Write(parameter.Type, Id(parameter.Name), 0, context)
                        + ";"
                );
        }

        private static string ArgumentsExpression(MethodModel method) =>
            method.Parameters.Count == 0 ? "null" : "arguments_";

        private static void EmitChannel(
            Writer w,
            ContractModel contract,
            Context context,
            bool dependencyInjection
        )
        {
            var client = contract.BaseName + "Client";
            var registration = contract.BaseName + "Registration";

            w.Open("internal sealed class " + client + " : " + contract.Clr);
            w.Line("private readonly " + Rt + "TypedChannel _channel;");
            w.Line();
            w.Open("public " + client + "(" + Rt + "IPlatformChannels channels)");
            w.Line(
                "_channel = " + Rt + "TypedChannel.Get(channels, " + registration + ".Contract);"
            );
            w.Close();
            foreach (var method in contract.Methods)
            {
                w.Line();
                EmitClientMethod(w, contract, method, context);
            }
            w.Close();
            w.Line();

            w.Open((contract.IsPublic ? "public" : "internal") + " static class " + registration);
            w.Line(
                "public static readonly "
                    + Rt
                    + "NativeContract Contract = new "
                    + Rt
                    + "NativeContract("
                    + Literal(contract.Name)
                    + ", "
                    + contract.Version.ToString(CultureInfo.InvariantCulture)
                    + "u, "
                    + Literal(contract.Hash)
                    + ");"
            );
            if (dependencyInjection)
            {
                const string services =
                    "global::Microsoft.Extensions.DependencyInjection.IServiceCollection";
                w.Line();
                w.Open(
                    "public static "
                        + services
                        + " Add"
                        + contract.BaseName
                        + "(this "
                        + services
                        + " services)"
                );
                w.Line(
                    "global::Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton<"
                        + contract.Clr
                        + ", "
                        + client
                        + ">(services);"
                );
                w.Line("return services;");
                w.Close();
            }
            w.Close();
        }

        private static void CatchClauses(Writer w, ContractModel contract, MethodModel method)
        {
            foreach (var code in method.Throws)
            {
                var error = contract.Errors.First(e => e.Code == code);
                w.Line(
                    "catch ("
                        + Rt
                        + "PluginException error_) when (error_.Code == "
                        + Literal(code)
                        + ")"
                );
                w.Open();
                w.Line("throw new " + error.Clr + "(error_.Message, error_.Details);");
                w.Close();
            }
        }

        private static void EmitClientMethod(
            Writer w,
            ContractModel contract,
            MethodModel method,
            Context context
        )
        {
            var wire = Literal(method.Wire);
            var resultPath = Literal(method.Wire + ".result");
            var hasCatch = method.Throws.Count > 0;
            var name = Id(method.Name);
            var token = method.CancellationName is { } t ? ", " + Id(t) : "";

            if (method.Kind == MethodKind.Stream)
            {
                w.Open(
                    "public async "
                        + method.ReturnClr
                        + " "
                        + name
                        + "("
                        + ParameterList(method, true)
                        + ")"
                );
                ArgumentsBlock(w, method, context);
                var tokenName = method.CancellationName is { } cn ? Id(cn) : "default";
                var item = Read(
                    method.Result!,
                    "item_",
                    Literal(method.Wire + ".item"),
                    0,
                    context
                );
                if (!hasCatch)
                {
                    w.Line(
                        "await foreach (var item_ in _channel.StreamAsync("
                            + wire
                            + ", "
                            + ArgumentsExpression(method)
                            + ", "
                            + tokenName
                            + "))"
                    );
                    w.Line("    yield return " + item + ";");
                }
                else
                {
                    w.Line(
                        "await using var enumerator_ = _channel.StreamAsync("
                            + wire
                            + ", "
                            + ArgumentsExpression(method)
                            + ", "
                            + tokenName
                            + ").GetAsyncEnumerator("
                            + tokenName
                            + ");"
                    );
                    w.Open("while (true)");
                    w.Line("object? item_;");
                    w.Open("try");
                    w.Line("if (!await enumerator_.MoveNextAsync())");
                    w.Line("    break;");
                    w.Line("item_ = enumerator_.Current;");
                    w.Close();
                    CatchClauses(w, contract, method);
                    w.Line("yield return " + item + ";");
                    w.Close();
                }
                w.Close();
                return;
            }

            var isAsync = method.Kind == MethodKind.Async;
            w.Open(
                "public "
                    + (isAsync ? "async " : "")
                    + method.ReturnClr
                    + " "
                    + name
                    + "("
                    + ParameterList(method, false)
                    + ")"
            );
            ArgumentsBlock(w, method, context);
            if (hasCatch)
                w.Open("try");
            var call = isAsync
                ? "await _channel.InvokeAsync("
                    + wire
                    + ", "
                    + ArgumentsExpression(method)
                    + token
                    + ")"
                : "_channel.Invoke(" + wire + ", " + ArgumentsExpression(method) + ")";
            if (method.Result is null)
                w.Line(call + ";");
            else
            {
                w.Line("var result_ = " + call + ";");
                w.Line("return " + Read(method.Result, "result_", resultPath, 0, context) + ";");
            }
            if (hasCatch)
            {
                w.Close();
                CatchClauses(w, contract, method);
            }
            w.Close();
        }

        // ---- callbacks --------------------------------------------------------------------------

        private static string KindName(MethodModel method) =>
            method.Kind == MethodKind.Sync
                ? (method.Thread == ThreadKind.Background ? "SyncBackground" : "Sync")
                : (method.Thread == ThreadKind.Background ? "AsyncBackground" : "Async");

        private static void EmitCallback(Writer w, ContractModel contract, Context context)
        {
            var callback = contract.BaseName + "Callback";
            w.Open((contract.IsPublic ? "public" : "internal") + " static class " + callback);
            w.Line(
                "public static readonly "
                    + Rt
                    + "NativeContract Contract = new "
                    + Rt
                    + "NativeContract("
                    + Literal(contract.Name)
                    + ", "
                    + contract.Version.ToString(CultureInfo.InvariantCulture)
                    + "u, "
                    + Literal(contract.Hash)
                    + ");"
            );
            w.Line();
            w.Open(
                "public static global::System.IDisposable Register("
                    + Rt
                    + "IPlatformChannels channels, "
                    + contract.Clr
                    + " implementation)"
            );
            w.Line("if (implementation is null)");
            w.Line("    throw new global::System.ArgumentNullException(nameof(implementation));");
            w.Line(
                "return "
                    + Rt
                    + "NativeCallbacks.Register(channels, new Dispatcher(implementation));"
            );
            w.Close();
            w.Line();

            w.Open("private sealed class Dispatcher : " + Rt + "NativeCallbackHandler");
            w.Line("private readonly " + contract.Clr + " _implementation;");
            w.Line();
            w.Line(
                "public Dispatcher("
                    + contract.Clr
                    + " implementation) => _implementation = implementation;"
            );
            w.Line();
            w.Line(
                "public override " + Rt + "NativeContract Contract => " + callback + ".Contract;"
            );
            w.Line();
            w.Open("public override " + Rt + "NativeCallbackKind Describe(string method)");
            w.Open("switch (method)");
            foreach (var method in contract.Methods)
                w.Line(
                    "case "
                        + Literal(method.Wire)
                        + ": return "
                        + Rt
                        + "NativeCallbackKind."
                        + KindName(method)
                        + ";"
                );
            w.Line("default: return " + Rt + "NativeCallbackKind.Unknown;");
            w.Close();
            w.Close();

            if (contract.Methods.Any(m => m.Kind == MethodKind.Sync))
            {
                w.Line();
                w.Open(
                    "public override object? Invoke(string method, global::System.Collections.Generic.IReadOnlyDictionary<string, object?> arguments)"
                );
                w.Open("switch (method)");
                foreach (var method in contract.Methods.Where(m => m.Kind == MethodKind.Sync))
                    EmitDispatchCase(w, method, context, false);
                w.Line("default: return base.Invoke(method, arguments);");
                w.Close();
                w.Close();
            }
            if (contract.Methods.Any(m => m.Kind == MethodKind.Async))
            {
                w.Line();
                w.Open(
                    "public override async global::System.Threading.Tasks.ValueTask<object?> InvokeAsync(string method, global::System.Collections.Generic.IReadOnlyDictionary<string, object?> arguments, global::System.Threading.CancellationToken cancellationToken)"
                );
                w.Open("switch (method)");
                foreach (var method in contract.Methods.Where(m => m.Kind == MethodKind.Async))
                    EmitDispatchCase(w, method, context, true);
                w.Line(
                    "default: return await base.InvokeAsync(method, arguments, cancellationToken);"
                );
                w.Close();
                w.Close();
            }
            w.Close();
            w.Close();
        }

        private static void EmitDispatchCase(
            Writer w,
            MethodModel method,
            Context context,
            bool isAsync
        )
        {
            w.Line("case " + Literal(method.Wire) + ":");
            w.Open();
            var arguments = new List<string>();
            for (var i = 0; i < method.Parameters.Count; i++)
            {
                var parameter = method.Parameters[i];
                var local = "p" + i.ToString(CultureInfo.InvariantCulture);
                var raw = "raw" + i.ToString(CultureInfo.InvariantCulture);
                var wire = Literal(parameter.Wire);
                var path = Literal(method.Wire + "." + parameter.Wire);
                var optional =
                    parameter.Default is not null || parameter.Type.Kind == TypeKind.Nullable;
                if (!optional)
                    w.Line(
                        parameter.Type.Clr
                            + " "
                            + local
                            + " = "
                            + Read(
                                parameter.Type,
                                Cv
                                    + "RequiredArgument(arguments, "
                                    + wire
                                    + ", "
                                    + Literal(method.Wire)
                                    + ")",
                                path,
                                0,
                                context
                            )
                            + ";"
                    );
                else
                {
                    var missing = parameter.Default?.Code ?? "default(" + parameter.Type.Clr + ")";
                    w.Line(
                        parameter.Type.Clr
                            + " "
                            + local
                            + " = arguments.TryGetValue("
                            + wire
                            + ", out var "
                            + raw
                            + ") ? "
                            + Read(parameter.Type, raw, path, 0, context)
                            + " : "
                            + missing
                            + ";"
                    );
                }
                arguments.Add(local);
            }
            if (method.CancellationName is not null)
                arguments.Add("cancellationToken");
            var call =
                "_implementation." + Id(method.Name) + "(" + string.Join(", ", arguments) + ")";
            if (isAsync)
                call = "await " + call;
            if (method.Result is null)
            {
                w.Line(call + ";");
                w.Line("return null;");
            }
            else if (method.Result.Kind == TypeKind.Nullable)
            {
                w.Line("var result = " + call + ";");
                w.Line("return " + Write(method.Result, "result", 0, context) + ";");
            }
            else
            {
                w.Line("return " + Write(method.Result, "(" + call + ")", 0, context) + ";");
            }
            w.Close();
        }
    }
}
