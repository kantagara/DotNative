using System.Xml.Linq;
using DotNative.Tooling;

[assembly: System.Reflection.AssemblyMetadata("DotNative.AndroidPermission", "location")]

internal static class NativeRequirementsTests
{
    private static void Require(bool value, string reason)
    {
        if (!value)
            throw new Exception(reason);
    }

    internal static void Run()
    {
        var root = Directory.CreateTempSubdirectory("dotnative-requirements-");
        try
        {
            void Reject(Action action, string error)
            {
                try
                {
                    action();
                }
                catch (InvalidDataException e)
                    when (e.Message.Contains(error, StringComparison.Ordinal))
                {
                    return;
                }
                throw new Exception($"Expected rejection containing {error}");
            }

            var app = root.FullName;
            var file = Path.Combine(
                root.CreateSubdirectory("Configuration").FullName,
                "Privacy.cs"
            );
            NativeDeclaration[] Read(string text, bool application)
            {
                File.WriteAllText(file, "using DotNative.Plugins;\n" + text);
                return ContractGenerate.ReadDeclarations([file], [], application).ToArray();
            }
            var geo = Read(
                """
                [assembly:System.Reflection.AssemblyMetadata("DotNative.AndroidPermission","location")]
                [assembly:AndroidPermission("internet")]
                [assembly:IosPermission("location")]
                [assembly:IosFramework("CoreLocation")]
                [assembly:MavenDependency("org.example:maps:1.2.0")]
                #if UNUSED
                [assembly:AndroidPermission("camera")]
                #endif
                """,
                false
            );
            Require(geo.Length == 5, "Lost source declaration or read disabled code");
            Require(
                ContractGenerate
                    .ReadPackageDeclarations(typeof(NativeRequirementsTests).Assembly.Location)
                    .Any(d => d.Kind == "AndroidPermission" && d.Value == "location"),
                "Missing packaged declaration"
            );
            var other = Read(
                """
                [assembly:AndroidPermission("approximateLocation")]
                [assembly:IosFramework("CoreMotion")]
                [assembly:MavenDependency("org.example:maps:1.2.0")]
                """,
                false
            );
            NativeRequirements Plan(string target, params NativeDeclaration[] items) =>
                NativeRequirements.Resolve(app, [], target, items);
            var android = Plan("android", [.. geo, .. other, .. geo]);
            Require(
                android.Describe() == Plan("android", [.. other, .. geo]).Describe(),
                "Order-dependent requirements"
            );
            Require(
                android.Maven.Single() == "org.example:maps:1.2.0"
                    && android.Gradle.Contains("strictly '1.2.0'"),
                "Missing Maven pin"
            );
            var manifest = XDocument.Parse(
                """
                <manifest xmlns:android="http://schemas.android.com/apk/res/android">
                    <uses-permission android:name="android.permission.INTERNET" />
                    <application />
                </manifest>
                """
            );
            android.MergeAndroid(manifest);
            android.MergeAndroid(manifest);
            Require(manifest.Descendants("uses-permission").Count() == 3, "Duplicated permission");
            Require(manifest.Root!.Element("application") != null, "Lost application element");
            Reject(
                () =>
                    android.MergeAndroid(
                        XDocument.Parse(
                            """
                            <manifest xmlns:android="http://schemas.android.com/apk/res/android">
                              <uses-permission android:name="android.permission.INTERNET" android:maxSdkVersion="30" />
                            </manifest>
                            """
                        )
                    ),
                "DNNATIVE003"
            );

            Reject(() => Plan("ios", geo), "LocationUsage");
            var usage = Read(
                """[assembly:LocationUsage("Find cafés & parks < 5 km away")]""",
                true
            );
            var apple = Plan("ios", [.. geo, .. other, .. usage]);
            Require(
                apple.Frameworks.SequenceEqual(["CoreLocation", "CoreMotion"]),
                "Unexpected framework order"
            );
            Require(apple.Gradle.Length == 0, "Maven leaked onto iOS");
            var dict = XDocument.Load(apple.PartialPlist(root.FullName)!).Root!.Element("dict")!;
            apple.MergeIos(dict);
            Require(
                dict.Elements("key").Single().Value == "NSLocationWhenInUseUsageDescription"
                    && dict.Element("string")!.Value.Contains("cafés & parks <"),
                "Incorrect usage text"
            );

            Reject(
                () => Plan("ios", usage.Single() with { IsApp = false }),
                "Only the application"
            );
            Reject(() => Plan("ios", [.. usage, .. usage]), "Duplicate");
            var legacy = Directory.CreateDirectory(Path.Combine(app, "Platform/iOS"));
            File.WriteAllText(
                Path.Combine(legacy.FullName, "Info.plist"),
                """
                <plist><dict><key>NSLocationWhenInUseUsageDescription</key><string>Existing</string></dict></plist>
                """
            );

            Reject(() => Plan("ios", [.. geo, .. usage]), "DNNATIVE003");
            Require(Plan("ios", geo).Describe().Contains("Existing"), "Lost legacy purpose");
            Reject(
                () =>
                    Plan("android", [.. geo, new("MavenDependency", "org.example:maps:2.0", file)]),
                "Conflicting Maven"
            );
            foreach (
                var bad in new[]
                {
                    "g:a:+",
                    "g:a:latest.release",
                    "g:a:1.0-SNAPSHOT",
                    "g:a:1.2' }",
                    "g:a:1.0\n",
                    "g:a:[1,2)",
                }
            )
            {
                Reject(
                    () => Plan("android", new NativeDeclaration("MavenDependency", bad, file)),
                    "DNNATIVE001"
                );
            }
            foreach (
                var bad in new NativeDeclaration[]
                {
                    new("AndroidPermission", "camra", file),
                    new("MicrophoneUsage", " ", file, true),
                    new("IosFramework", "-force_load", file),
                    new("IosPermission", "bad", file),
                }
            )
                Reject(() => Plan("ios", bad), "DNNATIVE001");
            Require(Plan("android").Gradle == "", "Removed plugin retained a pin");
            Require(
                Plan("ios").PartialPlist(root.FullName) == null,
                "Removed plugin left usage keys"
            );
            Console.WriteLine(
                "PASS declarative native requirements, permissions, dependencies, conflicts and removal"
            );
        }
        finally
        {
            root.Delete(true);
        }
    }
}
