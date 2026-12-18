using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace ContractApp;

internal sealed record ScenarioResult(string Name, bool Pass, bool Skipped, long Ms, string Detail);

/// <summary>Builds the JSON report and publishes it to stdout/log and a file.</summary>
internal static class Report
{
    internal const string Begin = "CONTRACT_APP_RESULT_BEGIN";
    internal const string End = "CONTRACT_APP_RESULT_END";
    internal const string FileName = "contract-app-result.json";

    internal static string Platform()
    {
        var overridden = Environment.GetEnvironmentVariable("CONTRACT_APP_PLATFORM");
        if (!string.IsNullOrEmpty(overridden))
            return overridden;
        if (OperatingSystem.IsAndroid())
            return "android";
        if (OperatingSystem.IsIOS())
            return "ios";
        if (OperatingSystem.IsMacOS())
            return "mac";
#if DOTNATIVE_ANDROID
        return "android";
#elif DOTNATIVE_IOS
        return "ios";
#elif DOTNATIVE_MACOS
        return "mac";
#else
        return RuntimeInformation.OSDescription;
#endif
    }

    internal static string Mode()
    {
        var overridden = Environment.GetEnvironmentVariable("CONTRACT_APP_MODE");
        if (overridden is "release" or "preview")
            return overridden;
        // The preview runs the app inside the DevHost process; release builds are the app itself.
        var process = Path.GetFileName(Environment.ProcessPath ?? "");
        return process.Contains("DevHost", StringComparison.OrdinalIgnoreCase)
            ? "preview"
            : "release";
    }

    internal static string ToJson(
        string platform,
        string mode,
        IReadOnlyList<ScenarioResult> results
    )
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteString("platform", platform);
            json.WriteString("mode", mode);
            json.WriteString(
                "timestamp",
                DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)
            );
            json.WriteString("runtime", RuntimeInformation.FrameworkDescription);
            json.WriteStartObject("summary");
            json.WriteNumber("passed", results.Count(r => r.Pass && !r.Skipped));
            json.WriteNumber("failed", results.Count(r => !r.Pass));
            json.WriteNumber("skipped", results.Count(r => r.Skipped));
            json.WriteEndObject();
            json.WriteStartArray("scenarios");
            foreach (var result in results)
            {
                json.WriteStartObject();
                json.WriteString("name", result.Name);
                json.WriteBoolean("pass", result.Pass);
                if (result.Skipped)
                    json.WriteBoolean("skipped", true);
                json.WriteNumber("ms", result.Ms);
                json.WriteString("detail", result.Detail);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// Writes the JSON between unique marker lines to stdout (and Android's log), and to a file in
    /// the app's writable temp directory (override: CONTRACT_APP_OUTPUT).
    /// </summary>
    internal static string Publish(string json)
    {
        string? written = null;
        try
        {
            var path =
                Environment.GetEnvironmentVariable("CONTRACT_APP_OUTPUT")
                ?? Path.Combine(Path.GetTempPath(), FileName);
            File.WriteAllText(path, json);
            written = path;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("CONTRACT_APP_FILE_FAILED " + error.Message);
        }
        Emit(Begin);
        Emit(json);
        Emit(End);
        return written ?? "";
    }

    private static void Emit(string line)
    {
        Console.WriteLine(line);
        Console.Out.Flush();
#if DOTNATIVE_ANDROID
        // linux-bionic NativeAOT reports OperatingSystem.IsAndroid() == false; rely on the build define.
        AndroidLog(line);
#endif
    }

    // Android's NativeAOT stdout is not routed to logcat; chunks stay below the logger limit.
    private static void AndroidLog(string line)
    {
        const int chunk = 3000;
        for (var offset = 0; offset < line.Length || offset == 0; offset += chunk)
        {
            var piece = line.Substring(offset, Math.Min(chunk, line.Length - offset));
            try
            {
                AndroidNative.Write(4, "ContractApp", piece);
            }
            catch (Exception)
            {
                return;
            }
            if (line.Length == 0)
                return;
        }
    }
}

internal static partial class AndroidNative
{
    [LibraryImport(
        "liblog.so",
        EntryPoint = "__android_log_write",
        StringMarshalling = StringMarshalling.Utf8
    )]
    internal static partial int Write(int priority, string tag, string text);
}
