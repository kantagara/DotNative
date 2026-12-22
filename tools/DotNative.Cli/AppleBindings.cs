using System.Text.RegularExpressions;

internal static partial class Preview
{
    private static async Task<(bool Physical, string? Device)> SelectAppleDevice(
        string platform,
        string? device,
        string? team,
        bool buildOnly,
        bool publishing = false
    )
    {
        if (platform == "ios" && !buildOnly && device is null)
            throw new ArgumentException("Select an iOS device or simulator with --device <UDID>.");
        var physicalIos = platform == "ios" && publishing;
        if (platform == "ios" && device is not null)
        {
            var selected = (await DeviceDiscovery.Discover(Console.Error.WriteLine)).FirstOrDefault(
                d => d.Platform == "ios" && (d.Id == device || d.UsbId == device)
            );
            if (selected is null)
                throw new ArgumentException(
                    "iOS device was not found; use dotnative devices to select a simulator or connected device."
                );
            physicalIos = selected.Kind == "physical";
            device = selected.Id;
        }
        if (!publishing && physicalIos && (team is null || !Regex.IsMatch(team, "^[A-Z0-9]{10}$")))
            throw new ArgumentException(
                "Physical iOS deployment requires --team <Apple Team ID> or DOTNATIVE_APPLE_TEAM."
            );
        return (physicalIos, device);
    }

    private static void AddDeviceSigning(List<string> arguments, string? team)
    {
        arguments.Add("-p:EnableCodeSigning=true");
        arguments.Add("-p:CodesignKey=Apple Development");
        arguments.Add("-p:CodesignProvision=Automatic");
        arguments.Add("-p:DevelopmentTeam=" + team);
    }

    private static Task<string> ReadBundleIdentifier(string plist) =>
        Capture(
            "/usr/bin/plutil",
            ["-extract", "CFBundleIdentifier", "raw", "-expect", "string", plist]
        );

    private static async Task<int> RunAppleBundle(
        string buildOutput,
        BindingsProject app,
        string platform,
        bool physicalIos,
        bool buildOnly,
        string? device,
        string description
    )
    {
        var bundle = Path.Combine(buildOutput, app.Name + ".app");
        if (!Directory.Exists(bundle))
            throw new DirectoryNotFoundException(bundle);
        if (!physicalIos)
        {
            foreach (
                var library in Directory.EnumerateFiles(
                    bundle,
                    "*.dylib",
                    SearchOption.AllDirectories
                )
            )
                await Exec("codesign", ["--force", "--sign", "-", library]);
            await Exec("codesign", ["--force", "--sign", "-", bundle]);
        }
        if (platform == "ios")
        {
            await Exec("/usr/bin/codesign", ["--verify", "--strict", bundle]);
            AppleBundleIdentity.Check(
                bundle,
                app.ApplicationId,
                await ReadBundleIdentifier(Path.Combine(bundle, "Info.plist"))
            );
        }
        Console.WriteLine($"{description} bundle: " + bundle);
        if (buildOnly)
            return 0;
        if (physicalIos)
        {
            await Exec(
                "xcrun",
                ["devicectl", "device", "install", "app", "--device", device!, bundle]
            );
            await LaunchPhysicalIos([
                "devicectl",
                "device",
                "process",
                "launch",
                "--terminate-existing",
                "--console",
                "--device",
                device!,
                app.ApplicationId,
            ]);
        }
        else if (platform == "ios")
        {
            await Exec("xcrun", ["simctl", "bootstatus", device!, "-b"]);
            await Exec("xcrun", ["simctl", "install", device!, bundle]);
            await Exec(
                "xcrun",
                [
                    "simctl",
                    "launch",
                    "--terminate-running-process",
                    "--console-pty",
                    device!,
                    app.ApplicationId,
                ]
            );
        }
        else
            await Exec(Path.Combine(bundle, "Contents/MacOS", app.Name), []);
        return 0;
    }
}
