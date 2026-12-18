using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace DotNative.Tooling;

public sealed record Device(
    string Id,
    string Name,
    string Platform,
    string Kind,
    string State,
    string Architecture,
    bool CanPreview,
    string? UsbId = null
);

public static class DeviceDiscovery
{
    public static string AndroidSdk =>
        Environment.GetEnvironmentVariable("ANDROID_HOME")
        ?? Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT")
        ?? (
            OperatingSystem.IsWindows()
                ? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Android",
                    "Sdk"
                )
                : Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    OperatingSystem.IsMacOS() ? "Library/Android/sdk" : "Android/Sdk"
                )
        );

    internal static IEnumerable<Device> ParseAppleDevices(JsonElement root)
    {
        static string? Text(JsonElement item, string key) =>
            item.ValueKind == JsonValueKind.Object
            && item.TryGetProperty(key, out var value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
        static JsonElement Child(JsonElement item, string key) =>
            item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value)
                ? value
                : default;
        foreach (var item in root.GetProperty("result").GetProperty("devices").EnumerateArray())
        {
            var properties = Child(item, "properties");
            var hardware = Child(properties, "hardware");
            var legacy = Child(item, "hardwareProperties");
            var state = Child(properties, "state");
            var device = Child(item, "deviceProperties");
            var connection = Child(properties, "connection");
            string? platform = Text(hardware, "platform") ?? Text(legacy, "platform");
            // Xcode 27 includes simulators in devicectl; simctl owns those entries.
            string? udid = Text(hardware, "udid") ?? Text(legacy, "udid");
            if (platform != "iOS" || udid is null || Guid.TryParse(udid, out _))
                continue;
            string? id = Text(item, "identifier");
            if (id is null)
                continue;
            string architecture = Text(Child(legacy, "cpuType"), "name") ?? "arm64";
            yield return new Device(
                id,
                Text(state, "name") ?? Text(device, "name") ?? udid,
                "ios",
                "physical",
                Text(connection, "state")
                    ?? Text(Child(item, "connectionProperties"), "tunnelState")
                    ?? "unknown",
                architecture,
                (Text(state, "developerModeStatus") ?? Text(device, "developerModeStatus"))
                    == "enabled",
                udid
            );
        }
    }

    public static async Task<List<Device>> Discover(Action<string>? warning = null)
    {
        var devices = new List<Device>();
        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
        {
            var platform = OperatingSystem.IsWindows() ? "windows" : "linux";
            var arch = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
            devices.Add(
                new(
                    platform,
                    Environment.MachineName,
                    platform,
                    "desktop",
                    "ready",
                    arch,
                    arch is "x64" or "arm64"
                )
            );
        }
        if (OperatingSystem.IsMacOS())
        {
            var arch = RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant();
            devices.Add(
                new(
                    "mac",
                    Environment.MachineName,
                    "mac",
                    "desktop",
                    "ready",
                    arch,
                    arch == "arm64"
                )
            );
            await Probe(
                warning,
                "iOS simulators",
                async () =>
                {
                    using var json = JsonDocument.Parse(
                        await Read("xcrun", ["simctl", "list", "devices", "available", "--json"])
                    );
                    foreach (
                        var runtime in json.RootElement.GetProperty("devices").EnumerateObject()
                    )
                    {
                        if (!runtime.Name.Contains(".iOS-", StringComparison.Ordinal))
                            continue;
                        foreach (var item in runtime.Value.EnumerateArray())
                            devices.Add(
                                new(
                                    item.GetProperty("udid").GetString()!,
                                    item.GetProperty("name").GetString()!,
                                    "ios",
                                    "simulator",
                                    item.GetProperty("state").GetString()!,
                                    arch,
                                    arch == "arm64"
                                )
                            );
                    }
                }
            );
            await Probe(
                warning,
                "iOS devices",
                async () =>
                {
                    var path = Path.Combine(
                        Path.GetTempPath(),
                        "dotnative-devices-" + Guid.NewGuid() + ".json"
                    );
                    try
                    {
                        await Read(
                            "xcrun",
                            ["devicectl", "list", "devices", "--json-output", path]
                        );
                        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(path));
                        devices.AddRange(ParseAppleDevices(json.RootElement));
                    }
                    finally
                    {
                        File.Delete(path);
                    }
                }
            );
        }
        var adb = Path.Combine(
            AndroidSdk,
            "platform-tools",
            OperatingSystem.IsWindows() ? "adb.exe" : "adb"
        );
        if (File.Exists(adb))
            await Probe(
                warning,
                "Android devices",
                async () =>
                {
                    foreach (var line in (await Read(adb, ["devices", "-l"])).Split('\n').Skip(1))
                    {
                        var parts = line.Split(
                            (char[]?)null,
                            StringSplitOptions.RemoveEmptyEntries
                        );
                        if (parts.Length < 2)
                            continue;
                        var id = parts[0];
                        var state = parts[1];
                        var model =
                            parts
                                .FirstOrDefault(x => x.StartsWith("model:"))
                                ?[6..].Replace('_', ' ')
                            ?? id;
                        var arch =
                            state == "device"
                                ? (
                                    await Read(
                                        adb,
                                        ["-s", id, "shell", "getprop", "ro.product.cpu.abi"]
                                    )
                                ).Trim()
                                : "unknown";
                        var emulator = id.StartsWith("emulator-", StringComparison.Ordinal);
                        devices.Add(
                            new(
                                id,
                                model,
                                "android",
                                emulator ? "emulator" : "physical",
                                state,
                                arch,
                                OperatingSystem.IsMacOS()
                                    && state == "device"
                                    && arch == "arm64-v8a"
                            )
                        );
                    }
                }
            );
        else
            warning?.Invoke(
                "Android discovery unavailable: install platform-tools or set ANDROID_HOME."
            );
        return devices;
    }

    private static async Task Probe(Action<string>? warning, string name, Func<Task> operation)
    {
        try
        {
            await operation();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            warning?.Invoke($"{name} discovery unavailable: {error.Message}");
        }
    }

    private static async Task<string> Read(string command, string[] args)
    {
        var info = new ProcessStartInfo(command)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in args)
            info.ArgumentList.Add(arg);
        using var process = Process.Start(info) ?? throw new IOException($"Cannot start {command}");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(true);
            await process.WaitForExitAsync();
            throw new IOException($"{command} discovery timed out.");
        }
        if (process.ExitCode != 0)
            throw new IOException((await stderr).Trim());
        return await stdout;
    }
}
