using System.Text;

internal static partial class Preview
{
    private static int RunDoctor(CliArguments arguments)
    {
        var probe = SystemProbe.Shared;
        var platforms = Doctor.Platforms(probe, arguments.Positional(0));
        var checks = Doctor.Run(
            probe,
            platforms,
            new DoctorOptions(
                arguments.Value("--dotnet") is { } dotnet ? Path.GetFullPath(dotnet) : "dotnet",
                arguments.Value("--xcode"),
                Environment.CurrentDirectory
            )
        );
        if (arguments.Has("--json"))
            Console.Write(Doctor.FormatJson(checks, platforms));
        else
        {
            var unicode = Console.OutputEncoding.CodePage == Encoding.UTF8.CodePage;
            var color =
                !Console.IsOutputRedirected
                && Environment.GetEnvironmentVariable("NO_COLOR") is null
                && Environment.GetEnvironmentVariable("TERM") != "dumb";
            Console.Write(Doctor.FormatText(checks, platforms, unicode, color));
        }
        return Doctor.ExitCode(checks);
    }
}
