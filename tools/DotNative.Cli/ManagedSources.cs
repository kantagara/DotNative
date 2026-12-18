using System.Text.Json;

internal static class ManagedSources
{
    // A prior NuGet restore may still import DotNative.App.targets, even when
    // development mode suppresses the PackageReference. The host adds its own entry.
    internal static bool IsAppEntry(JsonElement item, string sdkEntry)
    {
        var path = item.GetProperty("FullPath").GetString();
        return path == sdkEntry
            || (
                Path.GetFileName(path) == "AppEntry.cs"
                && item.TryGetProperty("DefiningProjectFullPath", out var project)
                && Path.GetFileName(project.GetString()) == "DotNative.App.targets"
            );
    }
}
