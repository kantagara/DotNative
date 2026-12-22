internal static class BindingsBuildDirectoryTests
{
    internal static void Run()
    {
        const string sdk = "/Users/dev/.dotnative/sdk/1";
        const string shared = sdk + "/artifacts/bindings-integration/build";
        Check("/Users/dev/App", "ios", shared + "/ios/App");
        Check("/Volumes/Work/App", "android", shared + "/android/App");
        foreach (var platform in new[] { "ios", "macos" })
        foreach (var app in new[] { "/Volumes/Work/App", "/private/tmp/App" })
            Check(app, platform, $"{app}/obj/DotNative/bindings/{platform}/App");

        static void Check(string app, string platform, string expected)
        {
            // Path.Combine joins with a backslash on Windows, where MSBuild accepts both.
            var actual = BindingsBuildDirectory
                .Resolve(sdk, app, platform, "App")
                .Replace('\\', '/');
            if (actual != expected)
                throw new Exception($"Expected {expected} for {platform}, got {actual}");
        }
    }
}
