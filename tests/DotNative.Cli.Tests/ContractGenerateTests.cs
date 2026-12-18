using System.Text.RegularExpressions;

/// <summary>'dotnative plugin generate': lock writing, --check, diagnostics and project discovery.</summary>
internal static class ContractGenerateTests
{
    private static string ReferenceContract()
    {
        using var stream =
            typeof(ContractGenerateTests).Assembly.GetManifestResourceStream("ReferenceContract.cs")
            ?? throw new Exception("Missing ReferenceContract.cs resource.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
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

    private static string NewProject(string contract)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            "dotnative-contract-tests-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(Path.Combine(directory, "Platform", "iOS"));
        File.WriteAllText(
            Path.Combine(directory, "Plugin.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\" />"
        );
        File.WriteAllText(Path.Combine(directory, "Contract.cs"), contract);
        return directory;
    }

    private static void TestSymlinks(List<string> created, string digest)
    {
        var project = NewProject(ReferenceContract());
        created.Add(project);
        var outside = Directory.CreateTempSubdirectory("dotnative-outside-").FullName;
        created.Add(outside);
        var target = Path.Combine(outside, "target");
        var ios = Path.Combine(project, "Platform", "iOS");
        var swift = Path.Combine(ios, "Plugin.Contracts.g.swift");
        var metadata = Directory.CreateDirectory(Path.Combine(project, "dotnative")).FullName;
        var lockPath = Path.Combine(metadata, "contracts.lock");

        void RejectLink(string relative)
        {
            foreach (var check in new[] { true, false })
            {
                var result = Generate(project, check);
                Require(
                    result.Code == 1
                        && result.Error.Contains("symlink")
                        && result.Error.Contains(relative)
                        && result.Output.Length == 0,
                    $"expected refusal for {relative}: " + result.Error + result.Output
                );
            }
        }

        try
        {
            File.CreateSymbolicLink(swift, target);
        }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows())
        {
            Console.WriteLine("SKIP plugin generate symlinks (Windows link privilege unavailable)");
            return;
        }
        RejectLink("Plugin.Contracts.g.swift");
        Require(!File.Exists(target) && !File.Exists(lockPath), "wrote through dangling link");
        File.Delete(swift);
        File.WriteAllText(target, "// old\n");
        File.CreateSymbolicLink(lockPath, target);
        RejectLink("dotnative/contracts.lock");
        Require(!File.Exists(swift) && File.ReadAllText(target) == "// old\n", "linked lock write");
        File.Delete(lockPath);

        Directory.Delete(ios);
        Directory.CreateSymbolicLink(ios, outside);
        RejectLink("Platform/iOS");
        Require(!File.Exists(swift) && !File.Exists(lockPath), "linked platform write");
        Directory.Delete(ios);
        Directory.CreateDirectory(ios);

        var old = Path.Combine(outside, "Old.g.swift");
        File.WriteAllText(old, "// old\n");
        Directory.CreateSymbolicLink(Path.Combine(ios, "nested"), outside);
        var previous = $"file Platform/iOS/nested/Old.g.swift sha256:{digest}\n";
        File.WriteAllText(lockPath, previous);
        RejectLink("Platform/iOS/nested/Old.g.swift");
        Require(
            File.ReadAllText(old) == "// old\n"
                && File.ReadAllText(lockPath) == previous
                && !File.Exists(swift),
            "stale cleanup followed a linked ancestor or partially generated files"
        );
        File.Delete(lockPath);
        File.WriteAllText(Path.Combine(outside, "Duplicate.cs"), ReferenceContract());
        File.WriteAllText(Path.Combine(outside, "A.kt"), "package external.source\n");
        var android = Directory
            .CreateDirectory(Path.Combine(project, "Platform", "Android"))
            .FullName;
        Directory.CreateSymbolicLink(Path.Combine(android, "external"), outside);
        File.WriteAllText(Path.Combine(android, "z.kt"), "package local.source\n");
        Require(
            ContractGenerate.KotlinPackage(project) == "local.source",
            "followed linked Kotlin tree"
        );
        Require(Generate(project).Code == 0, "followed linked C# tree");
        Console.WriteLine(
            "PASS plugin generate rejects linked outputs, locks and directory ancestors"
        );
    }

    internal static void Run()
    {
        var created = new List<string>();
        try
        {
            // Command table and help.
            var (command, rest) = CliCommands.Find([
                "plugin",
                "generate",
                "--project",
                "p",
                "--check",
            ]);
            Require(
                command == CliCommands.PluginGenerate
                    && rest.SequenceEqual(["--project", "p", "--check"]),
                "plugin generate routing"
            );
            var parsed = CommandLine.Parse(
                CliCommands.PluginGenerate,
                ["--project", "p", "--check"]
            );
            Require(
                parsed.Value("--project") == "p" && parsed.Has("--check"),
                "plugin generate options"
            );
            Require(
                CommandLine.FormatHelp(CliCommands.PluginGenerate).Contains("--check"),
                "plugin generate help"
            );
            Require(
                CliCommands.GroupHelp("plugin")!.Contains("plugin generate"),
                "plugin group help"
            );
            Require(
                CommandLine
                    .FormatOverview(CliCommands.All, CliCommands.Footer)
                    .Contains("plugin generate"),
                "overview lists plugin generate"
            );

            // Writes the lock for the reference contract.
            var project = NewProject(ReferenceContract());
            created.Add(project);
            var result = Generate(project);
            Require(result.Code == 0, "generate failed: " + result.Error);
            var lockPath = Path.Combine(project, "dotnative", "contracts.lock");
            Require(File.Exists(lockPath), "lock not written");
            var lockText = File.ReadAllText(lockPath);
            Require(
                lockText.StartsWith(
                    "# dotnative contracts lock v1 (generated by 'dotnative plugin generate')\ngenerator 1\n"
                ),
                "lock header: " + lockText
            );
            Require(
                Regex.IsMatch(lockText, "contract dotnative\\.contract-sample v1 [0-9a-f]{16}\n"),
                "channel contract entry: " + lockText
            );
            Require(
                Regex.IsMatch(
                    lockText,
                    "contract dotnative\\.contract-sample\\.host v1 [0-9a-f]{16}\n"
                ),
                "callback contract entry: " + lockText
            );
            Require(
                !lockText.Contains('\r')
                    && Regex.IsMatch(
                        lockText,
                        "file Platform/iOS/Plugin\\.Contracts\\.g\\.swift sha256:[0-9a-f]{64}\n"
                    )
                    && !lockText.Contains("Platform/Mac"),
                "lock lists the Swift file of the existing platform directory only: " + lockText
            );
            Require(
                File.Exists(Path.Combine(project, "Platform", "iOS", "Plugin.Contracts.g.swift"))
                    && !Directory.Exists(Path.Combine(project, "Platform", "Mac")),
                "swift file written for Platform/iOS only"
            );
            Require(
                result.Output.Contains("dotnative.contract-sample v1"),
                "output lists contracts"
            );

            // --check passes, writes nothing, then fails after the contract changes.
            var stamp = File.GetLastWriteTimeUtc(lockPath);
            Thread.Sleep(20);
            result = Generate(project, check: true);
            Require(
                result.Code == 0 && result.Output.Contains("up to date"),
                "check after generate: " + result.Error
            );
            Require(File.GetLastWriteTimeUtc(lockPath) == stamp, "check must not write");
            var contract = Path.Combine(project, "Contract.cs");
            File.WriteAllText(
                contract,
                File.ReadAllText(contract)
                    .Replace("int Add(int a, int b);", "long Add(int a, int b);")
            );
            result = Generate(project, check: true);
            Require(result.Code == 1, "check after edit must fail");
            Require(
                result.Error.Contains("stale")
                    && result.Error.Contains("dotnative/contracts.lock")
                    && result.Error.Contains("dotnative.contract-sample v1:")
                    && result.Error.Contains("dotnative plugin generate"),
                "check message: " + result.Error
            );
            Require(File.ReadAllText(lockPath) == lockText, "check must not rewrite the lock");
            result = Generate(project);
            Require(
                result.Code == 0 && File.ReadAllText(lockPath) != lockText,
                "regenerate updates the lock"
            );
            Require(Generate(project, check: true).Code == 0, "check passes again");
            File.Delete(lockPath);
            result = Generate(project, check: true);
            Require(
                result.Code == 1 && result.Error.Contains("missing  dotnative/contracts.lock"),
                "check reports a missing lock: " + result.Error
            );
            Console.WriteLine(
                "PASS plugin generate writes the lock, --check passes then fails after a contract edit or a missing lock"
            );

            // A second run is a no-op.
            Require(Generate(project).Code == 0, "regenerate");
            var before = File.GetLastWriteTimeUtc(lockPath);
            Thread.Sleep(20);
            result = Generate(project);
            Require(
                result.Code == 0
                    && File.GetLastWriteTimeUtc(lockPath) == before
                    && result.Output.Contains("0 file(s) written"),
                "idempotent generate: " + result.Output
            );

            // A lock written before files were named after the plugin lists Contracts.g.swift:
            // --check reports it obsolete, and generate deletes it.
            var legacy = Path.Combine(project, "Platform", "iOS", "Contracts.g.swift");
            File.WriteAllText(legacy, "// old\r\n");
            var digest = Convert.ToHexStringLower(
                System.Security.Cryptography.SHA256.HashData("// old\n"u8)
            );
            File.WriteAllText(
                lockPath,
                File.ReadAllText(lockPath).TrimEnd()
                    + "\nfile Platform/iOS/Contracts.g.swift sha256:"
                    + digest
                    + "\n"
            );
            result = Generate(project, check: true);
            Require(
                result.Code == 1
                    && result.Error.Contains("obsolete Platform/iOS/Contracts.g.swift"),
                "check reports the pre-rename file: " + result.Error
            );
            var previousLock = File.ReadAllText(lockPath);
            File.AppendAllText(legacy, "// user edit\n");
            foreach (var check in new[] { true, false })
            {
                result = Generate(project, check);
                Require(
                    result.Code == 1
                        && result.Error.Contains("modified")
                        && result.Error.Contains("Platform/iOS/Contracts.g.swift")
                        && File.ReadAllText(legacy) == "// old\r\n// user edit\n"
                        && File.ReadAllText(lockPath) == previousLock,
                    "edited stale output and lock must survive: " + result.Error
                );
            }
            Console.WriteLine(
                "PASS plugin generate preserves edited obsolete files and their lock"
            );
            File.WriteAllText(legacy, "// old\r\n");
            result = Generate(project);
            Require(
                result.Code == 0
                    && !File.Exists(legacy)
                    && result.Output.Contains("removed Platform/iOS/Contracts.g.swift")
                    && !File.ReadAllText(lockPath).Contains("Platform/iOS/Contracts.g.swift")
                    && Generate(project, check: true).Code == 0,
                "generate removes the pre-rename file: " + result.Output + result.Error
            );
            Console.WriteLine(
                "PASS plugin generate removes files the previous lock listed and no longer generates"
            );

            var escaped = Path.Combine(project, "Outside.g.swift");
            File.WriteAllText(escaped, "// old\n");
            var cleanLock = File.ReadAllText(lockPath);
            File.AppendAllText(lockPath, $"file Platform/../Outside.g.swift sha256:{digest}\n");
            result = Generate(project);
            Require(
                result.Code == 1 && result.Error.Contains("Unsafe") && File.Exists(escaped),
                "matching hash must not authorize path traversal"
            );
            File.WriteAllText(lockPath, cleanLock);
            TestSymlinks(created, digest);

            // Diagnostics surface as CLI errors and nothing is written.
            var broken = NewProject(
                """
                using DotNative.Plugins;
                namespace Broken;
                [NativeChannel("broken.api")]
                public interface IBroken { void Take(char value); int Wait(System.Threading.CancellationToken token); }
                """
            );
            created.Add(broken);
            result = Generate(broken);
            Require(result.Code == 1, "diagnostics must fail the command");
            Require(
                result.Error.Contains("DNCH001")
                    && result.Error.Contains("DNCH002")
                    && result.Error.Contains("Contract.cs("),
                "diagnostics with locations: " + result.Error
            );
            Require(
                !Directory.Exists(Path.Combine(broken, "dotnative")),
                "nothing written on errors"
            );
            Require(Generate(broken, check: true).Code == 1, "check reports errors too");
            Console.WriteLine(
                "PASS plugin generate reports DNCH diagnostics with locations and writes nothing"
            );

            // Projects without contracts, and discovery rules.
            var empty = NewProject("namespace Empty; public class Nothing { }");
            created.Add(empty);
            result = Generate(empty);
            Require(
                result.Code == 0
                    && result.Output.Contains("No [NativeChannel]")
                    && !Directory.Exists(Path.Combine(empty, "dotnative")),
                "no contracts: " + result.Output + result.Error
            );
            Require(Generate(empty, check: true).Code == 0, "check without contracts passes");

            var nested = NewProject(
                """
                using DotNative.Plugins;
                namespace Real;
                [NativeChannel("real.api")]
                public interface IReal { int Ping(); }
                """
            );
            created.Add(nested);
            foreach (var ignored in new[] { "bin", "obj", "example", "Platform/iOS" })
            {
                var folder = Path.Combine(nested, ignored);
                Directory.CreateDirectory(folder);
                File.WriteAllText(
                    Path.Combine(folder, "Ignored.cs"),
                    "using DotNative.Plugins; [NativeChannel(\"bad name\")] public interface IIgnored { void M(char c); }"
                );
            }
            File.WriteAllText(
                Path.Combine(nested, "example", "Example.csproj"),
                "<Project Sdk=\"Microsoft.NET.Sdk\" />"
            );
            Directory.Delete(Path.Combine(nested, "Platform", "iOS"), true);
            Directory.CreateDirectory(Path.Combine(nested, "Platform", "iOS"));
            File.WriteAllText(
                Path.Combine(nested, "Platform", "iOS", "Helper.cs"),
                "namespace Real { public class Helper { } }"
            );
            result = Generate(nested);
            Require(
                result.Code == 0
                    && File.ReadAllText(Path.Combine(nested, "dotnative", "contracts.lock"))
                        .Contains("contract real.api v1 "),
                "nested projects, bin and obj are skipped: " + result.Error
            );
            Require(
                !File.ReadAllText(Path.Combine(nested, "dotnative", "contracts.lock"))
                    .Contains("bad"),
                "ignored directories leaked"
            );
            Console.WriteLine(
                "PASS plugin generate skips bin, obj and nested projects, and tolerates projects without contracts"
            );

            // A contract file linked from outside the project directory is analysed like the build sees it.
            var shared = Path.Combine(
                Path.GetTempPath(),
                "dotnative-contract-shared-" + Guid.NewGuid().ToString("N")
            );
            Directory.CreateDirectory(shared);
            created.Add(shared);
            File.WriteAllText(
                Path.Combine(shared, "Shared.cs"),
                """
                using DotNative.Plugins;
                namespace Linked;
                [NativeChannel("linked.api")]
                public interface ILinked { int Ping(); }
                """
            );
            var linked = NewProject("namespace Linked { public class Local { } }");
            created.Add(linked);
            File.WriteAllText(
                Path.Combine(linked, "Plugin.csproj"),
                $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <ItemGroup>
                    <Compile Include="{Path.Combine(shared, "Shared.cs")}" Link="Shared.cs" />
                    <Compile Include="{Path.Combine(shared, "Missing.cs")}" />
                    <Compile Include="{shared}/*.cs" />
                  </ItemGroup>
                </Project>
                """
            );
            result = Generate(linked);
            Require(
                result.Code == 0
                    && File.ReadAllText(Path.Combine(linked, "dotnative", "contracts.lock"))
                        .Contains("contract linked.api v1 "),
                "a single-file Compile link outside the project directory is analysed: "
                    + result.Error
            );
            Console.WriteLine("PASS plugin generate follows single-file Compile links");

            // Implicit usings from the csproj, from Directory.Build.props and <Using> items.
            const string ImplicitContract = """
                using DotNative.Plugins;
                namespace Implicit;
                public record Item(string Name, List<string> Tags);
                [NativeChannel("implicit.api")]
                public interface IImplicit
                {
                    Task<Item> GetAsync(int id, CancellationToken cancellationToken = default);
                    Task<Thing> ThingAsync();
                }
                public record Thing(int Id);
                """;
            var plain = NewProject(
                ImplicitContract.Replace("Task<Thing>", "System.Threading.Tasks.Task<Thing>")
            );
            created.Add(plain);
            result = Generate(plain);
            Require(
                result.Code == 1 && result.Error.Contains("DNCH001"),
                "without ImplicitUsings the unresolved types are DNCH001: " + result.Error
            );
            var enabled = NewProject(ImplicitContract);
            created.Add(enabled);
            File.WriteAllText(
                Path.Combine(enabled, "Plugin.csproj"),
                "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>"
            );
            result = Generate(enabled);
            Require(
                result.Code == 0
                    && File.ReadAllText(Path.Combine(enabled, "dotnative", "contracts.lock"))
                        .Contains("contract implicit.api v1 "),
                "ImplicitUsings in the csproj applies the SDK usings: " + result.Error
            );
            var parent = Path.Combine(
                Path.GetTempPath(),
                "dotnative-contract-props-" + Guid.NewGuid().ToString("N")
            );
            created.Add(parent);
            Directory.CreateDirectory(parent);
            File.WriteAllText(
                Path.Combine(parent, "Directory.Build.props"),
                "<Project><PropertyGroup><ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>"
            );
            var inherited = NewProject(ImplicitContract);
            created.Add(inherited);
            var movedTo = Path.Combine(parent, "plugin");
            Directory.Move(inherited, movedTo);
            inherited = movedTo;
            result = Generate(inherited);
            Require(
                result.Code == 0,
                "ImplicitUsings from a parent Directory.Build.props applies: " + result.Error
            );
            var custom = NewProject(
                "using DotNative.Plugins;\nnamespace Custom;\n[NativeChannel(\"custom.api\")] public interface ICustom { Widget Get(); }\n"
            );
            created.Add(custom);
            File.WriteAllText(
                Path.Combine(custom, "Widgets.cs"),
                "namespace Widgets.Shared { public record Widget(int Id); }"
            );
            File.WriteAllText(
                Path.Combine(custom, "Plugin.csproj"),
                "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><Using Include=\"Widgets.Shared\" /></ItemGroup></Project>"
            );
            result = Generate(custom);
            Require(
                result.Code == 0,
                "a <Using Include> item in the csproj is a global using: " + result.Error
            );
            Console.WriteLine("PASS plugin generate applies implicit usings");

            // Project resolution.
            Require(
                ContractGenerate.ResolveDirectory(Path.Combine(project, "Plugin.csproj"))
                    == project,
                "csproj path resolves to its directory"
            );
            try
            {
                ContractGenerate.ResolveDirectory(Path.GetTempPath());
                throw new Exception("directory without a project accepted");
            }
            catch (FileNotFoundException) { }
            Console.WriteLine("PASS plugin generate project resolution");
        }
        finally
        {
            foreach (var directory in created)
                if (Directory.Exists(directory))
                    Directory.Delete(directory, true);
        }
    }
}
