{
    const string sdkEntry = "sdk/tools/AppEntry.cs";
    static bool IsEntry(string path, string project) =>
        ManagedSources.IsAppEntry(
            System.Text.Json.JsonSerializer.SerializeToElement(
                new { FullPath = path, DefiningProjectFullPath = project }
            ),
            sdkEntry
        );
    if (
        !IsEntry(sdkEntry, "app.csproj")
        || !IsEntry("nuget/tools/AppEntry.cs", "nuget/buildTransitive/DotNative.App.targets")
        || IsEntry("src/AppEntry.cs", "app.csproj")
        || IsEntry("nuget/tools/Other.cs", "nuget/buildTransitive/DotNative.App.targets")
    )
        throw new Exception("Managed host selected the wrong bootstrap sources.");
    Console.WriteLine("PASS managed host excludes the SDK and NuGet copies of AppEntry.cs");
}

{
    var folder = Directory.CreateTempSubdirectory();
    try
    {
        var project = Path.Combine(folder.FullName, "Demo.csproj");
        File.WriteAllText(
            project,
            """
            <Project><Import Project="nonexistent.targets"/>
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><PackageReference Include="DotNative.App" Version="1.2.3" /></ItemGroup>
            </Project>
            """
        );
        Require(
            ProjectDiscovery.Inspect(folder.FullName)
                == new ProjectInfo("Demo", "net10.0", null, "1.2.3")
        );
        File.WriteAllText(Path.Combine(folder.FullName, "Other.csproj"), "<Project/>");
        try
        {
            ProjectDiscovery.Resolve(folder.FullName);
            throw new Exception("Expected ambiguous project to fail");
        }
        catch (ArgumentException) { }
        Require(ProjectDiscovery.Resolve(project) == project);
        File.WriteAllText(
            project,
            """<!DOCTYPE x [<!ENTITY y SYSTEM "file:///missing">]><Project/>"""
        );
        try
        {
            ProjectDiscovery.Inspect(project);
            throw new Exception("Expected unsafe project XML to fail");
        }
        catch (System.Xml.XmlException) { }
        Console.WriteLine(
            "PASS tooling inspects declared project metadata without imports or DTDs"
        );
    }
    finally
    {
        folder.Delete(true);
    }
}

var devices = new List<Device>
{
    new("SIM-1", "Phone", "ios", "simulator", "Booted", "arm64", true),
    new("SIM-2", "Phone", "ios", "simulator", "Shutdown", "arm64", true),
    new("emulator-5554", "Android", "android", "emulator", "device", "arm64-v8a", true),
    new("USB-1", "Unauthorized", "android", "physical", "unauthorized", "unknown", false),
    new("mac", "Mac", "mac", "desktop", "ready", "arm64", true),
};
void Require(bool condition)
{
    if (!condition)
        throw new Exception("Device selection assertion failed.");
}
void Reject(string id, string? platform = null)
{
    try
    {
        Devices.Select(devices, id, platform);
    }
    catch (ArgumentException)
    {
        return;
    }
    throw new Exception("Invalid/ambiguous selection accepted: " + id);
}
Require(Devices.Select(devices, "sim-1", null).Platform == "ios");
Require(Devices.Select(devices, "emulator-5554", null).Platform == "android");
Require(Devices.Select(devices, "mac", null).Platform == "mac");
Require(Devices.Select(devices, "booted", null).Id == "SIM-1");
Require(Devices.Select(devices, null, "ios").Id == "SIM-1");
Require(Devices.Select(devices, "SIM-2", null).State == "Shutdown");
Require(!Devices.Select(devices, "USB-1", null).CanPreview);
Reject("Phone");
Reject("SIM-1", "android");
Reject("missing");
Console.WriteLine(
    "PASS device routing, booted selection, unavailable devices, duplicate names and platform mismatch"
);

devices.Add(new("windows", "Windows PC", "windows", "desktop", "ready", "x64", true));
devices.Add(new("linux", "Linux PC", "linux", "desktop", "ready", "arm64", true));
Require(Devices.Select(devices, "windows", null).Platform == "windows");
Require(Devices.Select(devices, null, "linux").Id == "linux");
Require(DesktopTarget.Resolve("windows", "x64") == ("x86_64-pc-windows-msvc", "WINDOWS", 4974));
Require(DesktopTarget.Resolve("windows", "arm64").Target == "aarch64-pc-windows-msvc");
Require(DesktopTarget.Resolve("linux", "x64").Target == "x86_64-unknown-linux-gnu");
Require(DesktopTarget.Resolve("linux", "arm64") == ("aarch64-unknown-linux-gnu", "LINUX", 4975));
try
{
    DesktopTarget.Resolve("linux", "x86");
    throw new Exception("Unsupported architecture accepted.");
}
catch (NotSupportedException) { }
Reject("windows", "linux");
Console.WriteLine("PASS Windows/Linux device selection, CPU targets and preview ports");

var pluginTemporary = Path.Combine(Path.GetTempPath(), "dotnative-plugin-tests-" + Guid.NewGuid());
try
{
    var template = Path.Combine(pluginTemporary, "template");
    Directory.CreateDirectory(template);
    File.WriteAllText(
        Path.Combine(template, "AppName.csproj"),
        "<Project><PropertyGroup><DotNativeStartupType>AppName.App</DotNativeStartupType><DotNativeRenderer>DOTNATIVE_RENDERER_CHOICE</DotNativeRenderer></PropertyGroup></Project>"
    );
    var nativeProject = PluginScaffold.Create(
        Path.Combine(pluginTemporary, "native"),
        "Tests.Native",
        false,
        "src/DotNative/DotNative.csproj",
        template
    );
    var example = Path.Combine(pluginTemporary, "native", "example", "TestsNativeDemo.csproj");
    Require(File.ReadAllText(example).Contains("<DotNativeRenderer>native</DotNativeRenderer>"));
    Require(
        File.ReadAllText(example)
            .Contains("<DotNativeStartupType>TestsNativeDemo.App</DotNativeStartupType>")
    );
    var exampleDir = Path.GetDirectoryName(example)!;
    Require(!File.Exists(Path.Combine(exampleDir, "Program.cs")));
    var exampleApp = File.ReadAllText(Path.Combine(exampleDir, "App.cs"));
    Require(exampleApp.Contains("public static void Main()"));
    Require(exampleApp.Contains("builder.Services.AddTestsNative()"));
    var nativeDirectory = Path.GetDirectoryName(nativeProject)!;
    foreach (var platform in new[] { "Android", "iOS", "Mac", "Windows", "Linux" })
        Require(
            Directory.GetFiles(Path.Combine(nativeDirectory, "Platform", platform)).Length == 1
        );
    Require(!Directory.Exists(Path.Combine(nativeDirectory, "Generated")));
    try
    {
        PluginScaffold.Create(nativeDirectory, "Tests.Native", false, "core.csproj");
        throw new Exception("Overwrote existing plugin");
    }
    catch (IOException) { }
    try
    {
        PluginScaffold.Create(
            Path.Combine(pluginTemporary, "bad"),
            "bad/name",
            false,
            "core.csproj"
        );
        throw new Exception("Accepted invalid plugin name");
    }
    catch (ArgumentException) { }
    Require(!Directory.Exists(Path.Combine(pluginTemporary, "bad")));
    var managedProject = PluginScaffold.Create(
        Path.Combine(pluginTemporary, "managed"),
        "Tests.Managed",
        true,
        "src/DotNative/DotNative.csproj"
    );
    var managed = System.Xml.Linq.XDocument.Load(managedProject);
    Require(managed.Descendants("TargetFrameworks").First().Value.Split(';').Length == 5);
    Require(!managed.Descendants("UseMaui").Any());
    var selection = File.ReadAllText(
        Path.Combine(Path.GetDirectoryName(managedProject)!, "PlatformSources.targets")
    );
    Require(selection.Contains("Compile Remove=\"Platform/**/*.cs\""));
    Require(selection.Contains("DNPLUGIN001") && selection.Contains("DOTNATIVE_LINUX"));
    Console.WriteLine(
        "PASS native and managed plugin scaffolds: five platforms, named channels, platform source selection, experimental diagnostic, overwrite rejection"
    );
}
finally
{
    if (Directory.Exists(pluginTemporary))
        Directory.Delete(pluginTemporary, true);
}

Require(DependencyRevision.IsValid("v0.1.0-preview.1"));
Require(DependencyRevision.IsValid("v1.2.3"));
Require(!DependencyRevision.IsValid("main") && !DependencyRevision.IsValid("../unsafe"));
var lightweight = new string('a', 40);
var annotated = new string('b', 40);
Require(
    DependencyRevision.TagCommit("v1.2.3", lightweight + "\trefs/tags/v1.2.3\n") == lightweight
);
Require(
    DependencyRevision.TagCommit(
        "v1.2.3",
        lightweight + "\trefs/tags/v1.2.3\n" + annotated + "\trefs/tags/v1.2.3^{}\n"
    ) == annotated
);
try
{
    DependencyRevision.TagCommit("v1.2.3", lightweight + "\trefs/tags/v1.2.30\n");
    throw new Exception("Missing version tag accepted");
}
catch (InvalidDataException) { }
Console.WriteLine(
    "PASS dependency version validation and lightweight/annotated release tag resolution"
);

Require(RendererSelection.Resolve(null, null) == ApplicationRenderer.Native);
Require(RendererSelection.Resolve(null, "skia") == ApplicationRenderer.Skia);
Require(RendererSelection.Resolve("native", "skia") == ApplicationRenderer.Native);
Require(RendererSelection.Resolve("SKIA", "native") == ApplicationRenderer.Skia);
try
{
    RendererSelection.Parse("unknown");
    throw new Exception("Invalid renderer accepted");
}
catch (ArgumentException) { }
foreach (var platform in new[] { "macos", "windows", "linux" })
{
    RendererSelection.RequireApplicationHost(ApplicationRenderer.Native, platform);
    try
    {
        RendererSelection.RequireApplicationHost(ApplicationRenderer.Skia, platform);
        throw new Exception("Unavailable Skia host accepted");
    }
    catch (NotSupportedException) { }
}
Console.WriteLine(
    "PASS renderer default, project selection, CLI override and unavailable-host diagnostics"
);

RendererSelection.RequireApplicationHost(ApplicationRenderer.Skia, "ios");
RendererSelection.RequireApplicationHost(ApplicationRenderer.Skia, "android");

using (
    var json = System.Text.Json.JsonDocument.Parse(
        """
{"result":{"devices":[
 {"identifier":"phone-id","properties":{"hardware":{"platform":"iOS","udid":"00000000-0000000000000000"},"state":{"name":"Phone"},"connection":{"state":"connected"}}},
 {"identifier":"sim","hardwareProperties":{"platform":"iOS","udid":"48B177A2-ABDF-40C5-A138-27AD48E213F0"}},
 {"identifier":"old","hardwareProperties":{"platform":"iOS","udid":"legacy-udid","cpuType":{"name":"arm64e"}},"deviceProperties":{"name":"Old","developerModeStatus":"enabled"},"connectionProperties":{"tunnelState":"connected"}}
]}}
"""
    )
)
{
    var apple = DeviceDiscovery.ParseAppleDevices(json.RootElement).ToArray();
    Require(
        apple.Length == 2 && apple[0].Name == "Phone" && !apple[0].CanPreview && apple[1].CanPreview
    );
}
var publishTemp = Path.Combine(Path.GetTempPath(), "dotnative-publish-test-" + Guid.NewGuid());
Directory.CreateDirectory(publishTemp);
try
{
    string profile = Path.Combine(publishTemp, "release.pubxml");
    void WriteProfile(string properties) =>
        File.WriteAllText(
            profile,
            "<Project><PropertyGroup>" + properties + "</PropertyGroup></Project>"
        );
    void RejectProfile(string platform)
    {
        try
        {
            MobilePublishProfile.Load(profile, platform);
        }
        catch (InvalidDataException)
        {
            return;
        }
        throw new Exception("Unsafe release profile accepted");
    }
    WriteProfile(
        "<CodesignKey>Apple Development: Test</CodesignKey><CodesignProvision>Test</CodesignProvision>"
    );
    RejectProfile("ios");
    WriteProfile(
        "<CodesignKey>Apple Distribution: Test</CodesignKey><CodesignProvision>Automatic</CodesignProvision>"
    );
    RejectProfile("ios");
    WriteProfile(
        "<CodesignKey>Apple Distribution: Test</CodesignKey><CodesignProvision>DistributionProfile</CodesignProvision>"
    );
    Require(
        MobilePublishProfile
            .Load(profile, "ios")
            .BuildArguments()
            .Contains("-p:ValidateXcodeVersion=true")
    );
    File.WriteAllText(Path.Combine(publishTemp, "test.keystore"), "fixture");
    File.WriteAllText(Path.Combine(publishTemp, "password.txt"), "fixture");
    var android =
        "<AndroidSigningKeyStore>test.keystore</AndroidSigningKeyStore><AndroidSigningKeyAlias>release</AndroidSigningKeyAlias><AndroidSigningStorePass>file:password.txt</AndroidSigningStorePass><AndroidSigningKeyPass>file:password.txt</AndroidSigningKeyPass>";
    WriteProfile(android);
    Require(
        MobilePublishProfile
            .Load(profile, "android")
            .BuildArguments()
            .Contains("-p:AndroidPackageFormats=aab")
    );
    WriteProfile(android.Replace("file:password.txt", "plaintext"));
    RejectProfile("android");
    WriteProfile(android.Replace(">release<", ">androiddebugkey<"));
    RejectProfile("android");
    WriteProfile(android + "<ValidateXcodeVersion>false</ValidateXcodeVersion>");
    RejectProfile("android");
}
finally
{
    Directory.Delete(publishTemp, true);
}
Console.WriteLine("PASS Apple device schema compatibility and release signing/profile safety");

CliToolingTests.Run();
NativeRequirementsTests.Run();
AppleBundleIdentityTests.Run();
AndroidRunnerTests.Run();
BindingsBuildDirectoryTests.Run();
MobileCoreTests.Run();
CoreCommandTests.Run();
ContractGenerateTests.Run();
KotlinGenerateTests.Run();
