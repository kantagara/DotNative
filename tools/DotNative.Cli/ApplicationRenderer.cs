internal static partial class Preview
{
    private static async Task<ApplicationRenderer> ResolveRenderer(
        string project,
        string dotnet,
        string? option
    )
    {
        // Imports and conditions must participate, just as they do for runtime selection.
        if (option is not null)
            return RendererSelection.Parse(option);
        var value = await Capture(
            dotnet,
            ["msbuild", project, "-nologo", "-getProperty:DotNativeRenderer"]
        );
        return RendererSelection.Resolve(null, value.Trim());
    }

    private static void SelectRenderer(ApplicationRenderer renderer, string platform)
    {
        RendererSelection.RequireApplicationHost(renderer, platform);
        Console.WriteLine($"Renderer: DotNative {renderer}");
    }
}
