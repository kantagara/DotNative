using System.Xml.Linq;

internal static partial class Preview
{
    private static async Task<List<XElement>> BuildApplicationCores(
        string project,
        string platform,
        string output,
        string target,
        bool managed
    )
    {
        var mobile = platform is "android" or "ios";
        var cores = new List<MobileCore>();
        var items = CoreProject
            .CompileItems(
                project,
                platform,
                output,
                CoreBindings.Generate,
                (header, library) => cores.Add(new(header, library, target, managed)),
                resolveImport: library =>
                    !mobile ? library
                    : managed && platform == "ios" ? "__Internal"
                    : library.Replace('-', '_')
            )
            .ToList();
        if (!mobile)
            return items;
        foreach (var core in cores)
        {
            if (core.Prebuilt() is { } path)
            {
                items.AddRange(core.Items(path));
                continue;
            }
            var environment = new Dictionary<string, string>();
            if (core.Shared)
            {
                var ndk =
                    Environment.GetEnvironmentVariable("ANDROID_NDK_HOME")
                    ?? Path.Combine(AndroidSdkDirectory(), "ndk/29.0.14206865");
                const string key = "CARGO_TARGET_AARCH64_LINUX_ANDROID_LINKER";
                environment[key] =
                    Environment.GetEnvironmentVariable(key)
                    ?? Path.Combine(
                        ndk,
                        "toolchains/llvm/prebuilt/darwin-x86_64/bin/aarch64-linux-android30-clang"
                    );
            }
            var result = await CommandOutput(
                "cargo",
                [
                    "rustc",
                    "--manifest-path",
                    core.Manifest,
                    "--lib",
                    "--release",
                    "--target",
                    target,
                    "--target-dir",
                    Path.Combine(output, "application-cores", core.Library),
                    "--crate-type",
                    core.Shared ? "cdylib" : "staticlib",
                    "--message-format=json-render-diagnostics",
                ],
                Path.GetDirectoryName(core.Manifest),
                environment
            );
            if (result.Error.Length > 0)
                Console.Error.Write(result.Error);
            if (result.ExitCode != 0)
                throw new InvalidOperationException(
                    $"DNCORE003: Cargo failed to build {core.Library} for {target}. Check the diagnostics above and run 'rustup target add {target}' if missing."
                );
            items.AddRange(core.Items(core.Artifact(result.Output)));
        }
        return items;
    }
}
