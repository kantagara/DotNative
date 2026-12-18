using DotNative.Contracts;

/// <summary>'dotnative plugin generate' for Kotlin: package resolution (design section 10) and the written file.</summary>
internal static class KotlinGenerateTests
{
    private const string Contract = """
        #nullable enable
        using DotNative.Plugins;
        namespace Sample;
        [NativeChannel("sample.api")] public interface IApi { int Add(int a, int b); }
        """;

    private static string Resource(string name)
    {
        using var stream =
            typeof(KotlinGenerateTests).Assembly.GetManifestResourceStream(name)
            ?? throw new Exception("Missing resource " + name);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Replace("\r\n", "\n");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    private static string NewProject(string contract, bool android, string? manifest = null)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "dotnative-kotlin-tests-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(directory);
        if (android)
            Directory.CreateDirectory(Path.Combine(directory, "Platform", "Android"));
        File.WriteAllText(
            Path.Combine(directory, "Plugin.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\" />"
        );
        File.WriteAllText(Path.Combine(directory, "Contract.cs"), contract);
        if (manifest is not null)
        {
            Directory.CreateDirectory(Path.Combine(directory, "dotnative"));
            File.WriteAllText(Path.Combine(directory, "dotnative", "plugin.json"), manifest);
        }
        return directory;
    }

    private static (int Code, string Output, string Error) Generate(
        string directory,
        bool check = false
    )
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var code = ContractGenerate.Run(directory, check, output, error);
        return (code, output.ToString(), error.ToString());
    }

    private static string Android(string directory, string name) =>
        Path.Combine(directory, "Platform", "Android", name);

    internal static void Run()
    {
        var created = new List<string>();
        string Project(string contract, bool android = true, string? manifest = null)
        {
            var directory = NewProject(contract, android, manifest);
            created.Add(directory);
            return directory;
        }
        try
        {
            // Reference contract: generated file equals the golden, lock lists it, --check works.
            var project = Project(
                Resource("ReferenceContract.cs"),
                manifest: "{ \"kotlinPackage\": \"com.dotnative.contractsample\" }"
            );
            var result = Generate(project);
            Require(result.Code == 0, "generate failed: " + result.Error);
            var generated = File.ReadAllText(Android(project, "Plugin.Contracts.g.kt"));
            Require(
                generated == Resource("Contracts.g.kt"),
                "Contracts.g.kt differs from tests/native/contracts/golden/Contracts.g.kt"
            );
            Require(
                !generated.Contains('\r')
                    && File.ReadAllBytes(Android(project, "Plugin.Contracts.g.kt"))[0] != 0xEF,
                "LF and no BOM"
            );
            var lockText = File.ReadAllText(Path.Combine(project, "dotnative", "contracts.lock"));
            Require(
                lockText.Contains("file Platform/Android/Plugin.Contracts.g.kt sha256:"),
                "lock lists the Kotlin file: " + lockText
            );
            result = Generate(project, check: true);
            Require(
                result.Code == 0 && result.Output.Contains("up to date"),
                "check after generate: " + result.Error
            );
            File.AppendAllText(Android(project, "Plugin.Contracts.g.kt"), "// edited\n");
            result = Generate(project, check: true);
            Require(
                result.Code == 1
                    && result.Error.Contains("changed  Platform/Android/Plugin.Contracts.g.kt"),
                "check detects an edited Kotlin file: " + result.Error
            );
            File.Delete(Android(project, "Plugin.Contracts.g.kt"));
            result = Generate(project, check: true);
            Require(
                result.Code == 1
                    && result.Error.Contains("missing  Platform/Android/Plugin.Contracts.g.kt"),
                "check detects a missing Kotlin file: " + result.Error
            );
            result = Generate(project);
            Require(
                result.Code == 0 && File.Exists(Android(project, "Plugin.Contracts.g.kt")),
                "regenerate restores the file: " + result.Error
            );
            Console.WriteLine(
                "PASS plugin generate writes the golden Kotlin file, lock entry and --check"
            );

            // plugin.json wins over an existing .kt file.
            project = Project(
                Contract,
                manifest: "{ \"kotlinPackage\": \"org.example.manifest\" }"
            );
            File.WriteAllText(
                Android(project, "Host.kt"),
                "package org.example.hand\n\nclass Host\n"
            );
            result = Generate(project);
            Require(
                result.Code == 0
                    && File.ReadAllText(Android(project, "Plugin.Contracts.g.kt"))
                        .Contains("\npackage org.example.manifest\n"),
                "plugin.json package: " + result.Error
            );
            Console.WriteLine("PASS kotlin package: plugin.json beats existing sources");

            // Existing .kt file in Platform/Android (first by ordinal path, comments and blank lines skipped).
            project = Project(Contract);
            File.WriteAllText(Android(project, "B.kt"), "package org.example.b\n");
            File.WriteAllText(
                Android(project, "A.kt"),
                "// header\n\n/* block */\n  package org.example.a.sub\n\nclass A\n"
            );
            Directory.CreateDirectory(Path.Combine(project, "Platform", "Android", "nested"));
            File.WriteAllText(Android(project, "nested/Z.kt"), "package org.example.z\n");
            result = Generate(project);
            Require(
                result.Code == 0
                    && File.ReadAllText(Android(project, "Plugin.Contracts.g.kt"))
                        .Contains("\npackage org.example.a.sub\n"),
                "package from sources: " + result.Error
            );
            Require(
                KotlinPackageOf(project) == "org.example.a.sub",
                "KotlinPackage resolves the first .kt in ordinal order"
            );
            Console.WriteLine("PASS kotlin package: taken from an existing .kt file");

            // A previously generated file is a valid package source on later runs.
            File.Delete(Android(project, "A.kt"));
            File.Delete(Android(project, "B.kt"));
            File.Delete(Android(project, "nested/Z.kt"));
            result = Generate(project);
            Require(
                result.Code == 0
                    && File.ReadAllText(Android(project, "Plugin.Contracts.g.kt"))
                        .Contains("\npackage org.example.a.sub\n"),
                "package survives from the generated file: " + result.Error
            );
            Console.WriteLine("PASS kotlin package: stable across regeneration");

            // Nothing to resolve from: clear error, nothing written.
            project = Project(Contract);
            result = Generate(project);
            Require(
                result.Code == 1
                    && result.Error.Contains("kotlinPackage")
                    && result.Error.Contains("Platform/Android"),
                "missing package error: " + result.Error
            );
            Require(
                !File.Exists(Android(project, "Plugin.Contracts.g.kt"))
                    && !File.Exists(Path.Combine(project, "dotnative", "contracts.lock")),
                "nothing is written when the package is unknown"
            );
            result = Generate(project, check: true);
            Require(
                result.Code == 1 && result.Error.Contains("kotlinPackage"),
                "check also reports it"
            );
            File.WriteAllText(Android(project, "NoPackage.kt"), "class NoPackage\n");
            Require(
                Generate(project).Code == 1,
                "a .kt file without a package declaration is not a source"
            );
            Console.WriteLine("PASS kotlin package: clear error when it cannot be resolved");

            // Invalid manifests.
            foreach (
                var manifest in new[]
                {
                    "{ \"kotlinPackage\": \"not a package\" }",
                    "{ \"kotlinPackage\": \"a..b\" }",
                    "{ \"kotlinPackage\": 5 }",
                    "{ \"kotlinPackage\": null }",
                    "{ not json",
                }
            )
            {
                project = Project(Contract, manifest: manifest);
                File.WriteAllText(Android(project, "Host.kt"), "package org.example.hand\n");
                result = Generate(project);
                Require(
                    result.Code == 1
                        && result.Error.Contains("plugin.json")
                        && !File.Exists(Android(project, "Plugin.Contracts.g.kt")),
                    $"invalid manifest {manifest}: {result.Code} {result.Error}"
                );
            }
            // A manifest without the key falls through to the sources.
            project = Project(Contract, manifest: "{ \"name\": \"x\" }");
            File.WriteAllText(Android(project, "Host.kt"), "package org.example.hand\n");
            result = Generate(project);
            Require(
                result.Code == 0
                    && File.ReadAllText(Android(project, "Plugin.Contracts.g.kt"))
                        .Contains("\npackage org.example.hand\n"),
                "manifest without kotlinPackage: " + result.Error
            );
            Console.WriteLine("PASS kotlin package: invalid and partial plugin.json");

            // Without Platform/Android nothing Kotlin is generated, and a broken manifest does not matter.
            project = Project(Contract, android: false, manifest: "{ not json");
            result = Generate(project);
            Require(
                result.Code == 0 && !Directory.Exists(Path.Combine(project, "Platform")),
                "no Android directory, no Kotlin: " + result.Error
            );
            Console.WriteLine("PASS kotlin generation needs Platform/Android");
        }
        finally
        {
            foreach (var directory in created)
                if (Directory.Exists(directory))
                    Directory.Delete(directory, true);
        }
    }

    private static string? KotlinPackageOf(string directory) =>
        ContractGenerate.KotlinPackage(directory);
}
