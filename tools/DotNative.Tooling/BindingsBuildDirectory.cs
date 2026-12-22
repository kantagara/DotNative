namespace DotNative.Tooling;

/// <summary>Chooses the MSBuild output directory of a platform SDK (bindings) build.</summary>
internal static class BindingsBuildDirectory
{
    /// <summary>
    /// The Apple SDK turns output paths into project-relative ones with MSBuild::MakeRelative,
    /// which returns the absolute path when both share no first folder (an app in /Volumes or
    /// /private/tmp, the installed SDK in /Users). The executable then lands outside the app
    /// bundle and dsymutil fails. Such apps build in their own obj directory.
    /// </summary>
    internal static string Resolve(string root, string appDirectory, string platform, string name)
    {
        var apple = platform is "ios" or "macos";
        var parent =
            apple && FirstFolder(root) != FirstFolder(appDirectory)
                ? Path.Combine(appDirectory, "obj/DotNative/bindings")
                : Path.Combine(root, "artifacts/bindings-integration/build");
        return Path.Combine(parent, platform, name);
    }

    private static string FirstFolder(string path) =>
        path.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
}
