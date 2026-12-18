using System.Text.Json;

internal enum ApplicationRuntime
{
    NativeAot,
    Managed,
}

internal static partial class Preview
{
    private static async Task<(
        ApplicationRenderer Renderer,
        ApplicationRuntime Runtime
    )> ResolveBindingsOptions(
        string project,
        string dotnet,
        string? rendererOption,
        string? runtimeOption
    )
    {
        if (rendererOption is not null && runtimeOption is not null)
            return (RendererSelection.Parse(rendererOption), ParseRuntime(runtimeOption));

        // Evaluate imports and conditions rather than inspecting raw project XML.
        using var evaluation = JsonDocument.Parse(
            await Capture(
                dotnet,
                [
                    "msbuild",
                    project,
                    "-nologo",
                    "-getProperty:DotNativeRenderer,DotNativeRuntime,PublishAot",
                ]
            )
        );
        var properties = evaluation.RootElement.GetProperty("Properties");
        var renderer = RendererSelection.Resolve(
            rendererOption,
            properties.GetProperty("DotNativeRenderer").GetString()?.Trim()
        );
        return (
            renderer,
            runtimeOption is null ? ProjectRuntime(properties) : ParseRuntime(runtimeOption)
        );
    }

    private static ApplicationRuntime ProjectRuntime(JsonElement properties)
    {
        var configured = properties.GetProperty("DotNativeRuntime").GetString();
        if (!string.IsNullOrWhiteSpace(configured))
            return ParseRuntime(configured);
        var publishAot = properties.GetProperty("PublishAot").GetString();
        if (string.IsNullOrWhiteSpace(publishAot))
            return ApplicationRuntime.NativeAot;
        if (!bool.TryParse(publishAot, out var enabled))
            throw new ArgumentException("PublishAot must be true or false.");
        return enabled ? ApplicationRuntime.NativeAot : ApplicationRuntime.Managed;
    }

    private static ApplicationRuntime ParseRuntime(string value) =>
        value.ToLowerInvariant() switch
        {
            "nativeaot" => ApplicationRuntime.NativeAot,
            "managed" => ApplicationRuntime.Managed,
            _ => throw new ArgumentException("Runtime must be nativeaot or managed."),
        };
}
