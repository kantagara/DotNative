using System.Diagnostics;
using System.IO.Compression;

internal static class AppleBundleIdentityTests
{
    internal static void Run()
    {
        const string requested = "dev.dotnative.dxtrail";
        const string template = "com.example.dotnativeapp";
        var root = Directory.CreateTempSubdirectory("dotnative-identity-");
        try
        {
            var project = Path.Combine(root.FullName, "Template.proj");
            File.WriteAllText(
                project,
                $"<Project><PropertyGroup><ApplicationId>{template}</ApplicationId></PropertyGroup></Project>"
            );
            var start = new ProcessStartInfo("dotnet")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                ArgumentList =
                {
                    "msbuild",
                    project,
                    "-nologo",
                    AppleBundleIdentity.Override(requested),
                    "-getProperty:ApplicationId",
                },
            };
            using var process = Process.Start(start)!;
            var evaluated = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0 || evaluated.Trim() != requested)
                throw new Exception(
                    "iOS ApplicationId was overridden by the template: " + evaluated
                );

            void Reject(Action action)
            {
                try
                {
                    action();
                }
                catch (InvalidDataException error)
                    when (error.Message.Contains("DNAPPLE001", StringComparison.Ordinal))
                {
                    return;
                }
                throw new Exception("Unexpected iOS bundle identity accepted");
            }

            AppleBundleIdentity.Check(project, requested, requested + "\n");
            Reject(() => AppleBundleIdentity.Check(project, requested, template));
            var package = Path.Combine(root.FullName, "app.ipa");
            using (var zip = ZipFile.Open(package, ZipArchiveMode.Create))
            {
                zip.CreateEntry("Payload/Trail.app/PlugIns/Other.appex/Info.plist");
                using var writer = new StreamWriter(
                    zip.CreateEntry("Payload/Trail.app/Info.plist").Open()
                );
                writer.Write(requested);
            }
            void Check(string id) =>
                AppleBundleIdentity
                    .CheckArchive(package, id, path => File.ReadAllTextAsync(path))
                    .GetAwaiter()
                    .GetResult();
            Check(requested);
            Reject(() => Check(template));
            using (var zip = ZipFile.Open(package, ZipArchiveMode.Update))
                zip.CreateEntry("Payload/Second.app/Info.plist");
            Reject(() => Check(requested));
            Console.WriteLine("PASS iOS application ID override and signed bundle identity guards");
        }
        finally
        {
            root.Delete(true);
        }
    }
}
