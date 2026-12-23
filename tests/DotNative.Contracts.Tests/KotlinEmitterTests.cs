using System.Diagnostics;
using System.Text;
using DotNative.Contracts;

/// <summary>
/// The Kotlin emitter: golden equality for the reference contract, a torture contract (snapshot and,
/// when a Kotlin compiler can be found, compiled against the SDK sources and android.jar), and unit
/// tests for identifier escaping and default-value rendering.
/// </summary>
internal static class KotlinEmitterTests
{
    private const string ReferencePackage = "com.dotnative.contractsample";
    private const string TorturePackage = "com.dotnative.torture";

    private static NativeEmitContext Context(string? package) =>
        new("/plugin", package, path => path == "Platform/Android", "Sample");

    private static string Emit(ContractSet set, string package = ReferencePackage)
    {
        var files = new KotlinEmitter().Emit(set, Context(package));
        Check.Equal(1, files.Count, "emitted file count");
        Check.Equal("Platform/Android/Sample.Contracts.g.kt", files[0].RelativePath, "path");
        return files[0].Content;
    }

    private static ContractSet Analyze(string source, bool allowErrors = false)
    {
        var sources = new List<(string Name, string Text)>();
        sources.Add(("Contract.cs", source));
        var analysis = ContractAnalysis.Analyze(TestCompilation.Create(sources, true));
        if (!allowErrors)
            Check.Sequence(
                [],
                analysis.Diagnostics.Select(ContractDiagnostics.Format),
                "diagnostics of the test contract"
            );
        return analysis.Set;
    }

    private static string Golden =>
        Path.Combine(
            Check.RepositoryRoot,
            "tests",
            "native",
            "contracts",
            "golden",
            "Contracts.g.kt"
        );

    private static string Torture => TestCompilation.Resource("KotlinTorture.cs");

    private static ContractSet TortureSet() => Analyze(Torture);

    private static IReadOnlyDictionary<string, DtoModel> NoDtos { get; } =
        new Dictionary<string, DtoModel>();

    internal static void Register(Action<string, Action> run)
    {
        run(
            "kotlin: reference contract equals the golden byte for byte",
            () =>
            {
                var actual = Emit(SnapshotTests.ReferenceAnalysis().Set);
                var expected = File.ReadAllText(Golden).Replace("\r\n", "\n");
                if (actual != expected)
                {
                    var a = actual.Split('\n');
                    var e = expected.Split('\n');
                    var line = 0;
                    while (line < a.Length && line < e.Length && a[line] == e[line])
                        line++;
                    throw new Exception(
                        $"Golden differs at line {line + 1}.\nExpected: {(line < e.Length ? e[line] : "<end>")}\nActual:   {(line < a.Length ? a[line] : "<end>")}"
                    );
                }
            }
        );
        run(
            "kotlin: golden carries the real contract hashes",
            () =>
            {
                var set = SnapshotTests.ReferenceAnalysis().Set;
                var golden = File.ReadAllText(Golden);
                foreach (var contract in set.Contracts)
                    Check.True(
                        golden.Contains($"// contract {contract.Name} v1 {contract.Hash}\n"),
                        "header hash of " + contract.Name
                    );
                Check.True(!golden.Contains("0000000000000000"), "placeholder hash left in golden");
                Check.True(!golden.Contains("1111111111111111"), "placeholder hash left in golden");
            }
        );
        run(
            "kotlin: output is deterministic, LF only and ends with one newline",
            () =>
            {
                var set = TortureSet();
                var first = Emit(set, TorturePackage);
                Check.Equal(first, Emit(TortureSet(), TorturePackage), "second run");
                Check.True(!first.Contains('\r'), "CR in output");
                Check.True(first.EndsWith("}\n") && !first.EndsWith("\n\n"), "trailing newline");
                Check.True(!first.Split('\n').Any(l => l.EndsWith(' ')), "trailing whitespace");
            }
        );
        run(
            "kotlin: emits nothing without Platform/Android and fails clearly without a package",
            () =>
            {
                var set = SnapshotTests.ReferenceAnalysis().Set;
                Check.Equal(
                    0,
                    new KotlinEmitter()
                        .Emit(set, new NativeEmitContext("/p", "a.b", _ => false))
                        .Count,
                    "no Android directory"
                );
                var error = Check.Throws<InvalidOperationException>(() =>
                    new KotlinEmitter().Emit(set, Context(null))
                );
                Check.True(error.Message.Contains("kotlinPackage"), error.Message);
            }
        );
        run(
            "kotlin: torture contract snapshot",
            () => Check.Snapshot("KotlinTorture.g.kt.txt", Emit(TortureSet(), TorturePackage))
        );
        run(
            "kotlin: torture contract shares DTOs, orders sections and names threads",
            () =>
            {
                var text = Emit(TortureSet(), TorturePackage);
                Check.Equal(1, Count(text, "\ndata class Pair("), "Pair declared once");
                Check.Equal(1, Count(text, "\nobject PairCodec "), "PairCodec declared once");
                // Channels sort by name: vendor.torture v3, vendor.torture.background v1,
                // vendor.torture.host v3, vendor.torture.two v1.
                var order = new[]
                {
                    "// vendor.torture v3",
                    "// vendor.torture.background v1",
                    "// vendor.torture.host v3",
                    "// vendor.torture.two v1",
                };
                var positions = order
                    .Select(o => text.IndexOf("\n" + o + "\n", StringComparison.Ordinal))
                    .ToArray();
                Check.True(
                    positions.All(p => p > 0) && positions.SequenceEqual(positions.OrderBy(p => p)),
                    "contract order"
                );
                Check.True(
                    text.Contains(
                        "    /** `[Background]`: called off the main looper. */\n    fun background(x: Int, result: NativeResult<Unit>)"
                    ),
                    "background doc"
                );
                // Interface-level [Background] applies to async methods but not to sync ones; [MainThread] wins.
                var two = Section(text, "interface TortureTwo", "object TortureTwoChannel");
                Check.True(
                    two.Contains(
                        "`[Background]`: called off the main looper. */\n    fun midpoint("
                    ),
                    "inherited background"
                );
                Check.True(
                    two.Contains("*/\n    fun midpoint(") && !two.Contains("*/\n    fun onMain("),
                    "MainThread override"
                );
                Check.True(!two.Contains("*/\n    fun syncStaysMain("), "sync stays main");
                var host = Section(text, "object TortureBackgroundHost", "\n}\n");
                Check.True(
                    host.Contains("HostThread.ANY"),
                    "interface-level [Background] callback"
                );
                Check.True(
                    host.Contains("fun onMain(x: Int): Int") && host.Contains("HostThread.MAIN"),
                    "MainThread callback"
                );
            }
        );
        run(
            "kotlin: reserved parameter names are renamed consistently",
            () =>
            {
                var text = Emit(TortureSet(), TorturePackage);
                Check.True(
                    text.Contains(
                        "fun glueNames(contract_: Int, result: Int, sink: Int, callback: Int, _impl_: Int, _args_: Int, _arguments_: Int, _reply_: Int): Int"
                    ),
                    "interface renames"
                );
                Check.True(text.Contains("val contract_ = _args.read("), "glue local renamed");
                Check.True(
                    text.Contains(
                        "fun resultNames(result: Int, sink: Int, callback: Int, result_: NativeResult<Int>)"
                    ),
                    "extra parameter avoids declared names"
                );
                Check.True(
                    text.Contains(
                        "fun callbackNames(callback: Int, result: Int, callback_: (Result<Int>) -> Unit): NativeCancellable"
                    ),
                    "host callback parameter"
                );
            }
        );
        run(
            "kotlin: channel-only and callback-only projects",
            () =>
            {
                var channel = Emit(Analyze(ChannelOnly), "a.b");
                Check.True(
                    channel.Contains("object SoloChannel") && !channel.Contains("HostCall"),
                    "channel only"
                );
                Check.True(
                    channel.Contains("// Types") && !channel.Contains("// Errors"),
                    "no empty sections"
                );
                var callback = Emit(Analyze(CallbackOnly), "a.b");
                Check.True(
                    callback.Contains("object SoloCallbacks")
                        && !callback.Contains("ChannelStream"),
                    "callback only"
                );
                Check.True(
                    !callback.Contains("// Types") && callback.Contains("// Errors"),
                    "sections"
                );
            }
        );
        run(
            "kotlin: colliding generated names fail with a clear message",
            () =>
            {
                var set = Analyze(
                    """
                    #nullable enable
                    using DotNative.Plugins;
                    namespace T;
                    public record Solo(int X);
                    [NativeChannel("t.solo")] public interface ISolo { Solo Get(); }
                    """
                );
                var error = Check.Throws<InvalidOperationException>(() => Emit(set, "a.b"));
                Check.True(
                    error.Message.Contains("'Solo'") && error.Message.Contains("rename"),
                    error.Message
                );
            }
        );
        run(
            "kotlin: keyword and identifier escaping",
            () =>
            {
                foreach (
                    var keyword in new[]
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
                    }
                )
                    Check.Equal("`" + keyword + "`", KotlinSyntax.Identifier(keyword), keyword);
                // Soft keywords and Swift/C++ keywords are ordinary Kotlin identifiers.
                foreach (
                    var plain in new[]
                    {
                        "by",
                        "get",
                        "set",
                        "value",
                        "data",
                        "init",
                        "where",
                        "override",
                        "internal",
                        "operator",
                        "delete",
                        "default",
                        "self",
                        "namespace",
                        "x",
                        "camelCase",
                        "_a",
                        "a_b",
                        "é",
                    }
                )
                    Check.Equal(plain, KotlinSyntax.Identifier(plain), plain);
                Check.Equal(
                    "odd_name_x",
                    KotlinSyntax.Identifier("odd-name.x"),
                    "invalid characters"
                );
                Check.Equal("_9lives", KotlinSyntax.Identifier("9lives"), "leading digit");
                Check.Equal("_u", KotlinSyntax.Identifier("_"), "lone underscore");
                Check.Equal("_u", KotlinSyntax.Identifier(""), "empty");
                Check.True(
                    KotlinSyntax.IsHardKeyword("when") && !KotlinSyntax.IsHardKeyword("When"),
                    "case sensitive"
                );
                Check.Equal(
                    "\"a\\\\b\\\"c\\$d\\n\\r\\t\\b\\u0001\\u007f\\u2028é\"",
                    KotlinSyntax.StringLiteral("a\\b\"c$d\n\r\t\b\u0001\u007f\u2028é"),
                    "string literal"
                );
                Check.Equal(
                    "\"\\ud83d\\ude00\"",
                    KotlinSyntax.StringLiteral("\ud83d\ude00"),
                    "surrogates are escaped"
                );
                Check.Equal("\"\\${e}\"", KotlinSyntax.StringLiteral("${e}"), "template start");
            }
        );
        run(
            "kotlin: default literals for every kind",
            () =>
            {
                var set = TortureSet();
                var dtos = set.Dtos.ToDictionary(d => d.Name);
                var members = dtos["WithDefaults"].Members.ToDictionary(m => m.Property);
                string Literal(string property)
                {
                    var member = members[property];
                    return KotlinSyntax.DefaultLiteral(
                        KotlinSyntax.Effective(member.Type, member.Default),
                        member.Default!,
                        dtos
                    );
                }
                var expected = new Dictionary<string, string>
                {
                    ["Count"] = "3",
                    ["Huge"] = "9000000000L",
                    ["U"] = "4000000000u",
                    ["UL"] = "18446744073709551615uL",
                    ["B"] = "255u",
                    ["US"] = "65535u",
                    ["SB"] = "-128",
                    ["S"] = "-32768",
                    ["Min"] = "Int.MIN_VALUE",
                    ["LMin"] = "Long.MIN_VALUE",
                    ["F"] = "1.5f",
                    ["Minute"] = "1E-05f",
                    ["D"] = "0.25",
                    ["Nan"] = "Double.NaN",
                    ["Inf"] = "Double.POSITIVE_INFINITY",
                    ["NegInf"] = "Float.NEGATIVE_INFINITY",
                    ["M"] = "BigDecimal(\"12.50\")",
                    ["Yes"] = "true",
                    ["Text"] = "\"a\\\"b\\\\c\\$d\\${e}\\n\\t\\u0001é\\u2028\"",
                    ["Nothing"] = "null",
                    ["Mode"] = "Mode.Auto",
                    ["Pair"] = "Pair(left = 0, right = 0)",
                    ["When"] = "ChannelDateTime(-621355968000000000L)",
                    ["Span"] = "ChannelDuration(0L)",
                    ["Id"] = "UUID(0L, 0L)",
                    ["Blank"] = "\"\"",
                    ["Blob"] = "null",
                    ["MaybeInt"] = "5",
                    ["MaybeMode"] = "Mode.On",
                    ["Neg"] = "-2.0",
                    ["Whole"] = "3.0f",
                    ["PlainDefault"] = "Plain.Second",
                    ["FlagsDefault"] = "Flags.All",
                    ["BigDefault"] = "Big.Max",
                    ["WideDefault"] = "Wide.Min",
                    ["ObjectDefault"] = "Mode.`object`",
                    ["NullableText"] = "\"x\"",
                    ["Dollar"] = "\"\\$\"",
                };
                foreach (var (property, text) in expected)
                    Check.Equal(text, Literal(property), property);
                Check.True(
                    Literal("Zero")
                        .StartsWith(
                            "Zeroes(flag = false, count = 0L, total = 0uL, f = 0.0f, d = 0.0, m = BigDecimal.ZERO, mode = Mode.fromRaw(0L), inner = Pair(left = 0, right = 0), text = \"\", blob = ByteArray(0), `when` = ChannelDateTime("
                        ),
                    Literal("Zero")
                );
                Check.True(
                    Literal("Zero").EndsWith("maybe = null, list = emptyList(), map = emptyMap())"),
                    Literal("Zero")
                );
                // Non-nullable reference types declared with "= null" become nullable.
                var nullable = KotlinSyntax.Effective(
                    new TypeRef(TypeKind.String, "string"),
                    new DefaultValue("null", "null")
                );
                Check.Equal("String?", KotlinSyntax.Type(nullable), "null default widens type");
                Check.Equal(
                    "String",
                    KotlinSyntax.Type(
                        KotlinSyntax.Effective(
                            new TypeRef(TypeKind.String, "string"),
                            new DefaultValue("\"\"", "\"\"")
                        )
                    ),
                    "other defaults keep type"
                );
                Check.Equal(
                    "a\"b\\c$d\n\t\u0001é",
                    KotlinSyntax.DecodeCSharpLiteral("\"a\\\"b\\\\c$d\\n\\t\\u0001\u00e9\""),
                    "C# literal decoding"
                );
                Check.Equal(
                    "\0\a\b\f\v\r\x41\U0001F600",
                    KotlinSyntax.DecodeCSharpLiteral("\"\\0\\a\\b\\f\\v\\r\\x41\\U0001F600\""),
                    "C# literal escapes"
                );
                Check.Equal(
                    -1L,
                    KotlinSyntax.EnumRaw(TypeKind.U64, "18446744073709551615"),
                    "ulong bit pattern"
                );
                Check.Equal(
                    "Long.MIN_VALUE",
                    KotlinSyntax.LongLiteral(long.MinValue, true),
                    "long min"
                );
                Check.Equal("-5L", KotlinSyntax.LongLiteral(-5, true), "negative long");
                Check.Equal(
                    "1.0f",
                    KotlinSyntax.DefaultLiteral(
                        new TypeRef(TypeKind.F32, "float"),
                        new DefaultValue("1", "((float)1F)"),
                        NoDtos
                    ),
                    "whole float"
                );
            }
        );
        run(
            "kotlin: torture output compiles against the SDK and behaves",
            () =>
            {
                var toolchain = KotlinToolchain.Find();
                if (toolchain is null)
                {
                    Console.WriteLine(
                        "SKIP kotlin torture compile: no Kotlin compiler found. Set KOTLIN_COMPILER_CP and KOTLIN_STDLIB (and optionally ANDROID_JAR), or install a Gradle distribution under ~/.gradle/wrapper/dists."
                    );
                    return;
                }
                var directory = Path.Combine(
                    Path.GetTempPath(),
                    "dotnative-kotlin-" + Guid.NewGuid().ToString("N")
                );
                Directory.CreateDirectory(directory);
                try
                {
                    var sources = new List<string>();
                    void Add(string name, string text)
                    {
                        var path = Path.Combine(directory, name);
                        File.WriteAllText(path, text, new UTF8Encoding(false));
                        sources.Add(path);
                    }
                    Add("Torture.g.kt", Emit(TortureSet(), TorturePackage));
                    Add(
                        "Reference.g.kt",
                        Emit(SnapshotTests.ReferenceAnalysis().Set, ReferencePackage)
                    );
                    Add(
                        "ChannelOnly.g.kt",
                        Emit(Analyze(ChannelOnly), "com.dotnative.solo.channel")
                    );
                    Add(
                        "CallbackOnly.g.kt",
                        Emit(Analyze(CallbackOnly), "com.dotnative.solo.callback")
                    );
                    Add("TortureCheck.kt", TestCompilation.Resource("KotlinTortureCheck.kt"));
                    toolchain.Compile(directory, sources);
                    var output = toolchain.Run(
                        directory,
                        "com.dotnative.torture.check.TortureCheckKt"
                    );
                    Console.WriteLine("  " + output.Trim().Replace("\n", "\n  "));
                }
                finally
                {
                    Directory.Delete(directory, true);
                }
            }
        );
    }

    private static int Count(string text, string needle)
    {
        var count = 0;
        for (
            var i = text.IndexOf(needle, StringComparison.Ordinal);
            i >= 0;
            i = text.IndexOf(needle, i + 1, StringComparison.Ordinal)
        )
            count++;
        return count;
    }

    private static string Section(string text, string start, string end)
    {
        var from = text.IndexOf(start, StringComparison.Ordinal);
        Check.True(from >= 0, "section start " + start);
        var to = text.IndexOf(end, from + start.Length, StringComparison.Ordinal);
        Check.True(to >= 0, "section end " + end);
        return text.Substring(from, to - from);
    }

    private const string ChannelOnly = """
        #nullable enable
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using DotNative.Plugins;
        namespace T;
        public record Item(string Name, int Qty = 1);
        [NativeChannel("t.solo")]
        public interface ISolo { Item Get(string name); Task<List<Item>> ListAsync(); void Clear(); }
        """;

    private const string CallbackOnly = """
        #nullable enable
        using System.Threading.Tasks;
        using DotNative.Plugins;
        namespace T;
        [NativeError("t.bad")] public sealed partial class BadException : NativeChannelException;
        [NativeCallback("t.solo.callbacks")]
        [NativeThrows(typeof(BadException))]
        public interface ISoloCallbacks { int Ask(int q); Task<string> QueryAsync(string q); }
        """;
}

/// <summary>Finds a Kotlin compiler (K2JVMCompiler) and the SDK inputs the way kotlin-jvm/run.sh expects them.</summary>
internal sealed class KotlinToolchain(
    string java,
    string compilerClasspath,
    string stdlib,
    string? androidJar
)
{
    internal static KotlinToolchain? Find()
    {
        var java = JavaExecutable();
        if (java is null)
            return null;
        var compiler = Environment.GetEnvironmentVariable("KOTLIN_COMPILER_CP");
        var stdlib = Environment.GetEnvironmentVariable("KOTLIN_STDLIB");
        if (string.IsNullOrEmpty(compiler) || string.IsNullOrEmpty(stdlib))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var dists = Path.Combine(home, ".gradle", "wrapper", "dists");
            if (!Directory.Exists(dists))
                return null;
            var lib = Directory
                .GetFiles(dists, "kotlin-compiler-embeddable-*.jar", SearchOption.AllDirectories)
                .Where(f => Path.GetFileName(Path.GetDirectoryName(f)) == "lib")
                .Select(f => Path.GetDirectoryName(f)!)
                .Where(d => Directory.GetFiles(d, "kotlin-stdlib-*.jar").Length > 0)
                .OrderByDescending(d => d, StringComparer.Ordinal)
                .FirstOrDefault();
            if (lib is null)
                return null;
            var names = new[]
            {
                "kotlin-compiler-embeddable-",
                "kotlin-stdlib-",
                "kotlin-script-runtime-",
                "kotlin-reflect-",
                "kotlin-daemon-embeddable-",
                "kotlinx-coroutines-core-jvm-",
                "annotations-",
            };
            compiler = string.Join(
                Path.PathSeparator,
                names
                    .Select(n =>
                        Directory
                            .GetFiles(lib, n + "*.jar")
                            .OrderBy(f => f, StringComparer.Ordinal)
                            .FirstOrDefault()
                    )
                    .Where(f => f is not null)
            );
            stdlib = Directory
                .GetFiles(lib, "kotlin-stdlib-*.jar")
                .OrderBy(f => f, StringComparer.Ordinal)
                .First();
        }
        return new KotlinToolchain(java, compiler, stdlib, AndroidJar());
    }

    private static string? JavaExecutable()
    {
        var home = Environment.GetEnvironmentVariable("JAVA_HOME");
        var name = OperatingSystem.IsWindows() ? "java.exe" : "java";
        if (!string.IsNullOrEmpty(home) && File.Exists(Path.Combine(home, "bin", name)))
            return Path.Combine(home, "bin", name);
        foreach (
            var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(
                Path.PathSeparator,
                StringSplitOptions.RemoveEmptyEntries
            )
        )
            if (File.Exists(Path.Combine(directory, name)))
                return Path.Combine(directory, name);
        return null;
    }

    private static string? AndroidJar()
    {
        var explicitJar = Environment.GetEnvironmentVariable("ANDROID_JAR");
        if (!string.IsNullOrEmpty(explicitJar) && File.Exists(explicitJar))
            return explicitJar;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roots = new[]
        {
            Environment.GetEnvironmentVariable("ANDROID_HOME"),
            Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT"),
            Path.Combine(home, "Library", "Android", "sdk"),
            Path.Combine(home, "Android", "Sdk"),
        };
        foreach (
            var root in roots.Where(r =>
                !string.IsNullOrEmpty(r) && Directory.Exists(Path.Combine(r!, "platforms"))
            )
        )
        {
            var jar = Directory
                .GetDirectories(Path.Combine(root!, "platforms"), "android-*")
                .Select(d => Path.Combine(d, "android.jar"))
                .Where(File.Exists)
                .OrderByDescending(p => p, StringComparer.Ordinal)
                .FirstOrDefault();
            if (jar is not null)
                return jar;
        }
        return null;
    }

    private static (int Code, string Output) Execute(string file, IEnumerable<string> arguments)
    {
        var info = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output + error.Result);
    }

    /// <summary>Compiles the SDK sources plus <paramref name="sources"/>; android.jar when found, else the run.sh shims.</summary>
    internal void Compile(string directory, IReadOnlyList<string> sources)
    {
        var sdk = Path.Combine(Check.RepositoryRoot, "native", "plugins", "android");
        var shims = Path.Combine(
            Check.RepositoryRoot,
            "tests",
            "native",
            "contracts",
            "kotlin-jvm"
        );
        var all = new List<string>();
        var classpath = stdlib;
        if (androidJar is null)
            all.AddRange(
                Directory
                    .GetFiles(shims, "android-shims*.kt")
                    .OrderBy(f => f, StringComparer.Ordinal)
            );
        else
            classpath += Path.PathSeparator + androidJar;
        foreach (
            var name in new[]
            {
                "PluginChannels.kt",
                "EventChannels.kt",
                "ChannelValues.kt",
                "TypedChannels.kt",
                "ThreadCalls.kt",
            }
        )
            all.Add(Path.Combine(sdk, name));
        all.AddRange(sources);
        var arguments = new List<string>
        {
            "-cp",
            compilerClasspath,
            "org.jetbrains.kotlin.cli.jvm.K2JVMCompiler",
            "-no-stdlib",
            "-no-reflect",
            "-jvm-target",
            "17",
            "-cp",
            classpath,
            "-d",
            Path.Combine(directory, "classes"),
        };
        arguments.AddRange(all);
        var (code, output) = Execute(java, arguments);
        if (code != 0 || output.Contains("error:"))
            throw new Exception("Kotlin compilation failed:\n" + output);
    }

    internal string Run(string directory, string mainClass)
    {
        var (code, output) = Execute(
            java,
            ["-cp", Path.Combine(directory, "classes") + Path.PathSeparator + stdlib, mainClass]
        );
        if (code != 0)
            throw new Exception("Kotlin check failed:\n" + output);
        return output;
    }
}
