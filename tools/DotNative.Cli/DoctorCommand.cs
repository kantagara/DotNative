using System.Text;

internal static partial class Preview
{
    private static async Task<int> RunDoctor(CliArguments arguments)
    {
        var probe = SystemProbe.Shared;
        var platforms = Doctor.Platforms(probe, arguments.Positional(0));
        if (!arguments.Has("--fix"))
            arguments.RejectAll(["--yes"], "without --fix");
        else
            arguments.RejectAll(["--json"], "with --fix");
        var options = new DoctorOptions(
            arguments.Value("--dotnet") is { } dotnet ? Path.GetFullPath(dotnet) : "dotnet",
            arguments.Value("--xcode"),
            Environment.CurrentDirectory,
            Path.Combine(AppContext.BaseDirectory, "sdk", "renderers")
        );
        var checks = Doctor.Run(probe, platforms, options);
        if (arguments.Has("--fix"))
        {
            var plan = Doctor.Repairs(probe, checks, options).ToArray();
            if (plan.Length == 0)
                Console.WriteLine("No automatic repairs available.");
            else
            {
                foreach (var (tool, args) in plan)
                    Console.WriteLine("  " + CommandText.Format(tool, args));
                var apply = arguments.Has("--yes");
                if (!apply && !Console.IsInputRedirected)
                {
                    Console.Write("Install these dependencies? [y/N] ");
                    apply = string.Equals(
                        Console.ReadLine()?.Trim(),
                        "y",
                        StringComparison.OrdinalIgnoreCase
                    );
                }
                if (apply)
                {
                    foreach (var (tool, args) in plan)
                        await Exec(tool, args, Environment.CurrentDirectory);
                    checks = Doctor.Run(new SystemProbe(), platforms, options);
                }
                else
                    Console.WriteLine("No changes made.");
            }
        }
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
