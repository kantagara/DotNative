internal enum ApplicationRenderer
{
    Native,
    Skia,
}

// Shared selection/capability policy for bindings and preview entry points.
internal static class RendererSelection
{
    internal static ApplicationRenderer Parse(string value) =>
        value.Trim().ToLowerInvariant() switch
        {
            "native" => ApplicationRenderer.Native,
            "skia" => ApplicationRenderer.Skia,
            _ => throw new ArgumentException(
                "Renderer must be native or skia. Use 'dotnative renderers' to compare them."
            ),
        };

    internal static ApplicationRenderer Resolve(string? option, string? configured) =>
        Parse(option ?? (string.IsNullOrWhiteSpace(configured) ? "native" : configured));

    internal static void RequireApplicationHost(ApplicationRenderer renderer, string platform)
    {
        if (renderer == ApplicationRenderer.Skia && platform is not ("ios" or "android"))
            throw new NotSupportedException(
                $"DotNative Skia has no application host for {platform} yet. Managed Skia application hosts are available for ios and android. No native fallback was selected. Use --renderer native to run with native controls."
            );
    }

    internal static string Guide =>
        """
            DotNative Native  (--renderer native)
              Platform controls and native views. Default for existing and new projects.
              Choose this for the current application hosts and native plugin views.

            DotNative Skia    (--renderer skia)
              DotNative draws the UI through SkiaSharp; the component API stays the same.
              Experimental mobile GPU hosts: iOS Metal and Android OpenGL ES.
              Use --bindings --runtime managed. Desktop app hosts, NativeAOT,
              hot reload and embedded native plugin views are not enabled.

            Project default: <DotNativeRenderer>native</DotNativeRenderer>
            One run:         dotnative run ios --bindings --project MyApp --renderer native
            New project:     dotnet new dotnative -n MyApp --renderer native
            Selection:       --renderer overrides the evaluated project property.
            .NET execution:  --runtime managed|nativeaot is a separate choice.
            """;
}
