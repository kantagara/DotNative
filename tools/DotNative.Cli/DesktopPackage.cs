using System.Xml.Linq;

internal static partial class Preview
{
    // Keep the original folder intact. WinUI resolves files relative to the real
    // executable, so the SDK extracts the complete payload before it starts.
    private static async Task<string> PackageDesktop(
        DesktopPublishTarget target,
        string dotnet,
        string folder,
        string executable
    )
    {
        var output = Path.GetDirectoryName(folder)!;
        var name = Path.GetFileName(folder);
        var linux = target.Platform == "linux";
        var file = name + (linux ? ".AppImage" : ".exe");
        var destination = Path.Combine(output, file);
        var work = Directory
            .CreateDirectory(Path.Combine(output, ".package-" + Guid.NewGuid().ToString("N")))
            .FullName;
        try
        {
            if (linux)
            {
                var appDir = Directory
                    .CreateDirectory(Path.Combine(work, name + ".AppDir"))
                    .FullName;
                foreach (
                    var input in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                )
                {
                    var dest = Path.Combine(
                        appDir,
                        "usr",
                        "bin",
                        Path.GetRelativePath(folder, input)
                    );
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    File.Copy(input, dest);
                }
                var command = Path.Combine(appDir, "AppRun");
                File.WriteAllText(
                    command,
                    $"#!/bin/sh\nexec \"$(dirname \"$0\")/usr/bin/{name}\" \"$@\"\n"
                );
                await Exec("chmod", ["+x", command, Path.Combine(appDir, "usr/bin", name)]);
                File.WriteAllText(
                    Path.Combine(appDir, name + ".desktop"),
                    $"[Desktop Entry]\nType=Application\nName={name}\nExec={name}\nIcon={name}\nCategories=Utility;\n"
                );
                File.WriteAllText(
                    Path.Combine(appDir, name + ".svg"),
                    """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64"><rect width="64" height="64" rx="14" fill="#0754d6"/><path fill="white" d="M16 12h14a20 20 0 1 1 0 40H16zm9 9v22h5a11 11 0 0 0 0-22z" fill-rule="evenodd"/></svg>"""
                );
                await Exec(
                    "appimagetool",
                    [appDir, Path.Combine(work, file)],
                    work,
                    new Dictionary<string, string>
                    {
                        { "ARCH", target.Architecture == "arm64" ? "aarch64" : "x86_64" },
                    }
                );
            }
            else
            {
                var project = Path.Combine(work, "Launcher.csproj");
                var prefix = Path.Combine(folder, "**", "*");
                new XDocument(
                    new XElement(
                        "Project",
                        new XAttribute("Sdk", "Microsoft.NET.Sdk"),
                        new XElement(
                            "PropertyGroup",
                            new XElement("OutputType", "WinExe"),
                            new XElement("TargetFramework", "net10.0"),
                            new XElement("AssemblyName", name),
                            new XElement("ImplicitUsings", "enable"),
                            new XElement("PublishSingleFile", "true"),
                            new XElement("SelfContained", "true"),
                            new XElement("EnableCompressionInSingleFile", "true"),
                            new XElement("IncludeAllContentForSelfExtract", "true"),
                            new XElement("DebugType", "none")
                        ),
                        new XElement(
                            "ItemGroup",
                            new XElement(
                                "Content",
                                new XAttribute("Include", prefix),
                                new XElement(
                                    "Link",
                                    "payload/%(RecursiveDir)%(Filename)%(Extension)"
                                ),
                                new XElement("CopyToPublishDirectory", "Always")
                            )
                        )
                    )
                ).Save(project);
                File.WriteAllText(
                    Path.Combine(work, "Program.cs"),
                    $$"""
                    using System.Diagnostics;
                    var directory = Path.Combine(AppContext.BaseDirectory, "payload");
                    var start = new ProcessStartInfo(Path.Combine(directory, "{{Path.GetFileName(
                        executable
                    )}}"))
                    {
                        UseShellExecute = false,
                        WorkingDirectory = directory
                    };
                    foreach(var argument in args) start.ArgumentList.Add(argument);
                    using var app = Process.Start(start) ?? throw new InvalidOperationException("Cannot start application.");
                    app.WaitForExit();
                    return app.ExitCode;
                    """
                );
                await Exec(
                    dotnet,
                    [
                        "publish",
                        project,
                        "-c",
                        "Release",
                        "-r",
                        target.RuntimeIdentifier,
                        "-p:ImportDirectoryBuildProps=false",
                        "-p:ImportDirectoryBuildTargets=false",
                        "-o",
                        Path.Combine(work, "out"),
                    ],
                    work
                );
                File.Move(Path.Combine(work, "out", file), Path.Combine(work, file));
            }
            File.Move(Path.Combine(work, file), destination, true);
            return destination;
        }
        finally
        {
            Directory.Delete(work, true);
        }
    }
}
