using System.Collections.Concurrent;
using System.Diagnostics;

namespace DotNative.Tooling;

internal sealed record ProbeResult(int ExitCode, string Output, string Error)
{
    internal bool Succeeded => ExitCode == 0;
}

/// <summary>
/// Read-only view of the host used by toolchain detection and doctor. Tests substitute a fake.
/// </summary>
internal interface IToolchainProbe
{
    string? Environment(string name);
    bool IsMacOS { get; }
    bool IsWindows { get; }
    bool IsLinux { get; }
    bool FileExists(string path);
    bool DirectoryExists(string path);
    IEnumerable<string> Directories(string path, string pattern = "*");
    string? ReadText(string path);
    bool IsWritable(string directory);

    /// <summary>Runs a tool; null when it cannot be started (not installed).</summary>
    ProbeResult? Run(string file, params string[] args);

    /// <summary>Absolute path of an executable on PATH, or null.</summary>
    string? Which(string name);
}

internal sealed class SystemProbe : IToolchainProbe
{
    // Detection runs once per process: repeated probes (doctor + build) reuse results.
    private readonly ConcurrentDictionary<string, ProbeResult?> _runs = new();

    internal static SystemProbe Shared { get; } = new();

    internal TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(30);

    public string? Environment(string name) =>
        System.Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;

    public bool IsMacOS => OperatingSystem.IsMacOS();
    public bool IsWindows => OperatingSystem.IsWindows();
    public bool IsLinux => OperatingSystem.IsLinux();

    public bool FileExists(string path) => File.Exists(path);

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public IEnumerable<string> Directories(string path, string pattern = "*") =>
        Directory.Exists(path) ? Directory.GetDirectories(path, pattern) : [];

    public string? ReadText(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    public bool IsWritable(string directory)
    {
        try
        {
            var probe = Path.Combine(directory, $".dotnative-write-{Guid.NewGuid():N}");
            using (File.Create(probe, 1, FileOptions.DeleteOnClose)) { }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public ProbeResult? Run(string file, params string[] args) =>
        _runs.GetOrAdd(file + "\0" + string.Join('\0', args), _ => RunUncached(file, args));

    private ProbeResult? RunUncached(string file, string[] args)
    {
        var info = new ProcessStartInfo(file)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };
        foreach (var arg in args)
            info.ArgumentList.Add(arg);
        // Machine-readable, English tool output.
        info.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
        info.Environment["DOTNET_NOLOGO"] = "1";
        info.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        Process? process;
        try
        {
            process = Process.Start(info);
        }
        catch (Exception error)
            when (error is System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            return null;
        }
        if (process is null)
            return null;
        using (process)
        {
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(Timeout))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException) { }
                return new ProbeResult(-1, "", $"{file} timed out after {Timeout.TotalSeconds}s");
            }
            return new ProbeResult(process.ExitCode, output.Result, error.Result);
        }
    }

    public string? Which(string name)
    {
        var extensions = OperatingSystem.IsWindows()
            ? (Environment("PATHEXT") ?? ".EXE;.CMD;.BAT").Split(';')
            : [""];
        foreach (
            var directory in (Environment("PATH") ?? "").Split(
                Path.PathSeparator,
                StringSplitOptions.RemoveEmptyEntries
            )
        )
        foreach (var extension in extensions)
        {
            var candidate = Path.Combine(directory, name + extension);
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }
}
