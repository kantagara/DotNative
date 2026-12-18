namespace DotNative.Tooling;

public static class Toolchain
{
    public static IReadOnlyList<string> Platforms { get; } =
        Array.AsReadOnly<string>(["ios", "android", "mac", "windows", "linux"]);

    public static IReadOnlyList<DoctorCheck> Check(string? platform = null)
    {
        if (platform is not null and not "all" && !Platforms.Contains(platform))
            throw new ArgumentException("Unsupported platform.", nameof(platform));
        var probe = SystemProbe.Shared;
        return Doctor.Run(
            probe,
            Doctor.Platforms(probe, platform),
            new DoctorOptions(
                RendererDirectory: Path.Combine(AppContext.BaseDirectory, "sdk", "renderers")
            )
        );
    }
}
