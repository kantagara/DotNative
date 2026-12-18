using System.Diagnostics;
using System.Text;
using DotNative.Contracts;

/// <summary>
/// An app compiles the native sources of every plugin together: one Swift module (swiftc rejects two
/// files with the same name, and two top-level declarations with the same name), one Kotlin package
/// (<c>com.dotnative.plugins</c> for the FaliNamIgrac ports) and one C++ link. These tests generate
/// several different plugins with the real emitters and compile the results side by side.
/// </summary>
internal static class MultiPluginTests
{
    private const string Alpha = """
        #nullable enable
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using DotNative.Plugins;
        namespace Acme;
        public record AlphaItem(string Name, int Qty = 1);
        public enum AlphaMode { Fast, Slow }
        [NativeError("alpha.bad")] public sealed partial class AlphaBadException : NativeChannelException;
        [NativeChannel("acme.alpha")]
        [NativeThrows(typeof(AlphaBadException))]
        public interface IAlpha { AlphaItem Get(string name); Task<List<AlphaItem>> ListAsync(AlphaMode mode); void Clear(); }
        [NativeCallback("acme.alpha.callbacks")]
        public interface IAlphaCallbacks { int Ask(int q); }
        """;

    private const string Beta = """
        #nullable enable
        using System.Threading.Tasks;
        using DotNative.Plugins;
        namespace Acme;
        public record BetaPoint(double X, double Y);
        [NativeChannel("acme.beta")]
        public interface IBeta { BetaPoint Mid(BetaPoint a, BetaPoint b); Task<string> NameAsync(); }
        """;

    // No namespace: the C++ namespace falls back to GeneratedContracts. Both plugins call their
    // record "Item" with a different shape, which is only safe in C++ (separate namespaces).
    private const string Gamma = """
        #nullable enable
        using DotNative.Plugins;
        public record Item(string Name);
        [NativeChannel("t.gamma")]
        public interface IGamma { Item Get(); }
        """;

    private const string Delta = """
        #nullable enable
        using DotNative.Plugins;
        public record Item(long Id, bool Flag);
        [NativeChannel("t.delta")]
        public interface IDelta { Item Get(long id); }
        """;

    private static ContractSet Analyze(string source)
    {
        var analysis = ContractAnalysis.Analyze(
            TestCompilation.Create([("Contract.cs", source)], true)
        );
        Check.Sequence(
            [],
            analysis.Diagnostics.Select(ContractDiagnostics.Format),
            "diagnostics of the test contract"
        );
        return analysis.Set;
    }

    private static readonly string[] AllDirectories =
    [
        "Platform/iOS",
        "Platform/Mac",
        "Platform/Android",
        "Platform/Windows",
        "Platform/Linux",
    ];

    /// <summary>Runs every emitter for a plugin the way 'plugin generate' does.</summary>
    private static List<GeneratedFile> Generate(string plugin, ContractSet set)
    {
        var context = new NativeEmitContext(
            "/" + plugin,
            "com.dotnative.plugins",
            AllDirectories.Contains,
            plugin
        );
        return NativeEmitters.All().SelectMany(e => e.Emit(set, context)).ToList();
    }

    private static List<(string Plugin, List<GeneratedFile> Files)> Plugins() =>
        [
            (
                "DotNative.ContractSample",
                Generate("DotNative.ContractSample", SnapshotTests.ReferenceAnalysis().Set)
            ),
            ("DotNative.Alpha", Generate("DotNative.Alpha", Analyze(Alpha))),
            ("DotNative.Beta", Generate("DotNative.Beta", Analyze(Beta))),
        ];

    private static string Write(string directory, string relative, string content)
    {
        var path = Path.Combine(directory, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return path;
    }

    private static string Temp(string kind)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "dotnative-multi-" + kind + "-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(directory);
        return directory;
    }

    internal static void Register(Action<string, Action> run)
    {
        run(
            "multi-plugin: generated file names are unique across plugins and carry the plugin name",
            () =>
            {
                var names = Plugins()
                    .SelectMany(p => p.Files.Select(f => Path.GetFileName(f.RelativePath)))
                    .ToList();
                // Two platform directories share content, but within one directory names must differ.
                foreach (var directory in AllDirectories)
                {
                    var inDirectory = Plugins()
                        .SelectMany(p => p.Files)
                        .Where(f => f.RelativePath.StartsWith(directory + "/"))
                        .Select(f => Path.GetFileName(f.RelativePath))
                        .ToList();
                    Check.Equal(inDirectory.Count, inDirectory.Distinct().Count(), directory);
                }
                Check.True(
                    names.All(n => n.Contains(".Contracts.g.") && n != "Contracts.g.swift"),
                    "plugin-prefixed names: " + string.Join(", ", names)
                );
                Check.True(
                    names.Contains("DotNative.Alpha.Contracts.g.kt"),
                    "name is <plugin>.Contracts.g.<ext>"
                );
            }
        );
        run(
            "multi-plugin: Swift files of different plugins type-check together with the SDK",
            () =>
            {
                if (
                    !OperatingSystem.IsMacOS()
                    || SwiftEmitterTests.Swiftc(["--version"]) is not { Code: 0 }
                )
                {
                    Console.WriteLine(
                        "SKIP multi-plugin swift: swiftc is not available on this machine"
                    );
                    return;
                }
                var directory = Temp("swift");
                try
                {
                    // One module, as the app build compiles it: plugins' Platform/iOS directories side by side.
                    var files = new List<string>();
                    foreach (var (plugin, generated) in Plugins())
                    foreach (
                        var file in generated.Where(f => f.RelativePath.StartsWith("Platform/iOS/"))
                    )
                        files.Add(Write(directory, plugin + "/" + file.RelativePath, file.Content));
                    Check.Equal(3, files.Count, "one Swift file per plugin");
                    var sdk = Directory
                        .GetFiles(
                            Path.Combine(Check.RepositoryRoot, "native", "plugins", "apple"),
                            "*.swift"
                        )
                        .Order(StringComparer.Ordinal);
                    var arguments = new List<string>
                    {
                        "-typecheck",
                        "-swift-version",
                        "5",
                        "-parse-as-library",
                        "-whole-module-optimization",
                    };
                    arguments.AddRange(sdk);
                    arguments.AddRange(files);
                    var result = SwiftEmitterTests.Swiftc(arguments)!.Value;
                    Check.True(result.Code == 0, "swiftc -typecheck failed:\n" + result.Output);
                    Check.True(
                        !result.Output.Contains("warning:"),
                        "swiftc warnings:\n" + result.Output
                    );
                }
                finally
                {
                    Directory.Delete(directory, true);
                }
            }
        );
        run(
            "multi-plugin: Kotlin files of different plugins in one package compile together",
            () =>
            {
                var toolchain = KotlinToolchain.Find();
                if (toolchain is null)
                {
                    Console.WriteLine(
                        "SKIP multi-plugin kotlin: no Kotlin compiler found (see the kotlin torture test)"
                    );
                    return;
                }
                var directory = Temp("kotlin");
                try
                {
                    var sources = new List<string>();
                    foreach (var (plugin, generated) in Plugins())
                    foreach (
                        var file in generated.Where(f =>
                            f.RelativePath.StartsWith("Platform/Android/")
                        )
                    )
                        sources.Add(
                            Write(directory, plugin + "/" + file.RelativePath, file.Content)
                        );
                    Check.Equal(3, sources.Count, "one Kotlin file per plugin");
                    foreach (var source in sources)
                        Check.True(
                            File.ReadAllText(source).Contains("\npackage com.dotnative.plugins\n"),
                            "shared package"
                        );
                    toolchain.Compile(directory, sources);
                }
                finally
                {
                    Directory.Delete(directory, true);
                }
            }
        );
        run(
            "multi-plugin: C++ headers of different plugins compile in separate TUs and link into one binary",
            () =>
            {
                var compiler = CppEmitterTests.Compiler();
                if (compiler is null)
                {
                    Console.WriteLine("SKIP multi-plugin cpp: no C++ compiler on PATH");
                    return;
                }
                var directory = Temp("cpp");
                try
                {
                    var plugins = Plugins();
                    plugins.Add(("DotNative.Gamma", Generate("DotNative.Gamma", Analyze(Gamma))));
                    plugins.Add(("DotNative.Delta", Generate("DotNative.Delta", Analyze(Delta))));
                    var units = new List<string>();
                    var headers = new List<string>();
                    var includes = new List<string>();
                    var index = 0;
                    foreach (var (plugin, generated) in plugins)
                    {
                        var header = generated.First(f =>
                            f.RelativePath.StartsWith("Platform/Linux/")
                        );
                        Write(
                            directory,
                            plugin + "/Platform/Linux/" + Path.GetFileName(header.RelativePath),
                            header.Content
                        );
                        includes.Add(directory + "/" + plugin + "/Platform/Linux");
                        headers.Add(Path.GetFileName(header.RelativePath));
                        // One TU per plugin, plus the same header included from a second TU.
                        foreach (var suffix in new[] { "a", "b" })
                            units.Add(
                                Write(
                                    directory,
                                    $"unit{index}{suffix}.cpp",
                                    $"#include \"{Path.GetFileName(header.RelativePath)}\"\nint plugin{index}{suffix}() {{ return 0; }}\n"
                                )
                            );
                        index++;
                    }
                    // A TU that sees every header at once, as an app that registers all plugins does.
                    var all = new StringBuilder();
                    foreach (var header in headers)
                        all.Append($"#include \"{header}\"\n");
                    all.Append("int main() { return 0; }\n");
                    units.Add(Write(directory, "main.cpp", all.ToString()));

                    var objects = new List<string>();
                    foreach (var unit in units)
                    {
                        var output = unit[..^4] + ".o";
                        var arguments = new List<string>
                        {
                            "-std=c++17",
                            "-Wall",
                            "-Wextra",
                            "-Werror",
                            "-pthread",
                            "-c",
                            unit,
                            "-o",
                            output,
                            "-I",
                            Path.Combine(Check.RepositoryRoot, "native", "plugins", "cpp"),
                        };
                        foreach (var include in includes)
                            arguments.AddRange(["-I", include]);
                        var (code, text) = Run(compiler, arguments);
                        Check.True(code == 0, "compile " + Path.GetFileName(unit) + ":\n" + text);
                        objects.Add(output);
                    }
                    var link = new List<string>(objects)
                    {
                        "-pthread",
                        "-o",
                        Path.Combine(directory, "app"),
                    };
                    var (linkCode, linkText) = Run(compiler, link);
                    Check.True(linkCode == 0, "link failed:\n" + linkText);
                }
                finally
                {
                    Directory.Delete(directory, true);
                }
            }
        );
    }

    private static (int Code, string Output) Run(string file, IEnumerable<string> arguments)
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
}
