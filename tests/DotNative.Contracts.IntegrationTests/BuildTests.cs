using System.Diagnostics;
using System.Text;

/// <summary>
/// Build-level staleness check: a tiny plugin project outside the repository imports
/// eng/DotNative.Contracts.targets, and real 'dotnet build' runs show DNCH100 appearing and
/// disappearing as the contract, the lock file and the opt-out property change.
/// Skipped when DOTNATIVE_SKIP_BUILD_TESTS=1.
/// </summary>
internal static class BuildTests
{
    private static readonly TimeSpan BuildLimit = TimeSpan.FromMinutes(6);

    private sealed record Outcome(int ExitCode, string Output);

    private static string Dotnet =>
        Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host
            ? host
            : "dotnet";

    private static Outcome Execute(string workingDirectory, params string[] arguments)
    {
        var start = new ProcessStartInfo(Dotnet)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_NOLOGO"] = "1";
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        using var process =
            Process.Start(start) ?? throw new InvalidOperationException("dotnet did not start.");
        var output = new StringBuilder();
        void Append(string? line)
        {
            if (line is null)
                return;
            lock (output)
                output.AppendLine(line);
        }
        process.OutputDataReceived += (_, e) => Append(e.Data);
        process.ErrorDataReceived += (_, e) => Append(e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        if (!process.WaitForExit(BuildLimit))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException(
                "dotnet " + string.Join(' ', arguments) + " did not finish in time."
            );
        }
        process.WaitForExit();
        lock (output)
            return new Outcome(process.ExitCode, output.ToString());
    }

    private sealed class Plugin : IDisposable
    {
        private const string Contract = """
            using DotNative.Plugins;

            namespace Tiny;

            [NativeChannel("tiny.plugin", Version = 1)]
            public interface ITiny
            {
                int Add(int a, int b);
            }
            """;

        private const string ChangedContract = """
            using DotNative.Plugins;

            namespace Tiny;

            [NativeChannel("tiny.plugin", Version = 1)]
            public interface ITiny
            {
                int Add(int a, int b);
                int Subtract(int a, int b);
            }
            """;

        public Plugin()
        {
            Directory = Path.Combine(
                Path.GetTempPath(),
                "dotnative-contracts-build-" + Guid.NewGuid().ToString("N")
            );
            System.IO.Directory.CreateDirectory(Directory);
            Project = Path.Combine(Directory, "Tiny.csproj");
            WriteProject(natives: null);
            File.WriteAllText(Path.Combine(Directory, "Contract.cs"), Contract);
        }

        public string Directory { get; }

        public string Project { get; }

        public string LockPath => Path.Combine(Directory, "dotnative", "contracts.lock");

        public void WriteProject(bool? natives)
        {
            var root = Check.RepositoryRoot.Replace('\\', '/');
            File.WriteAllText(
                Project,
                $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net10.0</TargetFramework>
                    <Nullable>enable</Nullable>
                    <ImplicitUsings>enable</ImplicitUsings>
                    {(
                    natives is { } value
                        ? $"<DotNativeContractNatives>{(value ? "true" : "false")}</DotNativeContractNatives>"
                        : ""
                )}
                  </PropertyGroup>
                  <ItemGroup>
                    <ProjectReference Include="{root}/src/DotNative/DotNative.csproj" />
                  </ItemGroup>
                  <Import Project="{root}/eng/DotNative.Contracts.targets" />
                </Project>
                """
            );
        }

        public void ChangeContract() =>
            File.WriteAllText(Path.Combine(Directory, "Contract.cs"), ChangedContract);

        public Outcome Generate() =>
            Execute(
                Check.RepositoryRoot,
                "run",
                "--project",
                Path.Combine(Check.RepositoryRoot, "tools", "DotNative.Cli"),
                "--",
                "plugin",
                "generate",
                "--project",
                Directory
            );

        public Outcome Build() =>
            Execute(
                Directory,
                "build",
                Project,
                "--disable-build-servers",
                "-nologo",
                "-v:m",
                "-p:UseSharedCompilation=false"
            );

        public void Dispose()
        {
            try
            {
                System.IO.Directory.Delete(Directory, recursive: true);
            }
            catch (IOException) { }
        }
    }

    private static void RequireSuccess(Outcome outcome, string what)
    {
        if (outcome.ExitCode != 0)
            throw new Exception($"{what} failed (exit {outcome.ExitCode}):\n{outcome.Output}");
    }

    private static void RequireStale(Outcome outcome, params string[] mentions)
    {
        if (outcome.ExitCode == 0)
            throw new Exception(
                "The build succeeded but should have failed with DNCH100:\n" + outcome.Output
            );
        Check.Contains(outcome.Output, "error DNCH100", "build output");
        foreach (var mention in mentions)
            Check.Contains(outcome.Output, mention, "DNCH100 message");
    }

    internal static void Register(Action<string, Action> run)
    {
        if (Environment.GetEnvironmentVariable("DOTNATIVE_SKIP_BUILD_TESTS") == "1")
            return;
        Plugin? plugin = null;
        Plugin Current() => plugin ??= new Plugin();
        void Cleanup() => plugin?.Dispose();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Cleanup();

        run(
            "build: a plugin with a current contracts.lock builds",
            () =>
            {
                var project = Current();
                RequireSuccess(project.Generate(), "plugin generate");
                Check.True(
                    File.Exists(project.LockPath),
                    "plugin generate wrote dotnative/contracts.lock"
                );
                RequireSuccess(project.Build(), "build with a current lock");
            }
        );
        run(
            "build: changing the contract without regenerating fails with DNCH100 naming the contract and the fix",
            () =>
            {
                var project = Current();
                project.ChangeContract();
                RequireStale(
                    project.Build(),
                    "tiny.plugin",
                    "dotnative plugin generate",
                    "dotnative/contracts.lock"
                );
            }
        );
        run(
            "build: regenerating makes the changed contract build again",
            () =>
            {
                var project = Current();
                RequireSuccess(project.Generate(), "plugin generate");
                RequireSuccess(project.Build(), "build after regeneration");
            }
        );
        run(
            "build: a missing contracts.lock fails with DNCH100",
            () =>
            {
                var project = Current();
                File.Delete(project.LockPath);
                RequireStale(
                    project.Build(),
                    "tiny.plugin",
                    "dotnative plugin generate",
                    "missing"
                );
            }
        );
        run(
            "build: DotNativeContractNatives=false opts out of the check",
            () =>
            {
                var project = Current();
                project.WriteProject(natives: false);
                RequireSuccess(project.Build(), "build with the opt-out");
                project.WriteProject(natives: true);
                RequireStale(project.Build(), "tiny.plugin");
            }
        );
    }
}
