using System.Text.RegularExpressions;

/// <summary>
/// The Android classes a project copies from the template. The native core calls them by name,
/// so a copy from another DotNative version builds and then fails when the application starts.
/// </summary>
internal static partial class AndroidRunner
{
    internal const string Classes = "Platform/Android/app/src/main/java/com/dotnative/runtime";

    /// <summary>Refuses a project whose classes do not belong to the SDK that builds it.</summary>
    internal static void Check(string application, string sdk)
    {
        var current = Path.Combine(sdk, "templates/DotNative.App", Classes);
        var copy = Path.Combine(application, Classes);
        if (!File.Exists(Host(copy)) || Version(copy) == Version(current))
            return;
        throw new InvalidOperationException(
            "DNANDROID001: The Android classes in this project belong to another DotNative version, "
                + "and the application would stop at start. Copy the matching ones: "
                + $"cp \"{current}/\"*.java \"{copy}/\""
        );
    }

    private static string Host(string folder) => Path.Combine(folder, "NativeHost.java");

    private static string Version(string folder) =>
        Declaration().Match(File.ReadAllText(Host(folder))).Value;

    [GeneratedRegex(@"int RUNNER = \d+")]
    private static partial Regex Declaration();
}
