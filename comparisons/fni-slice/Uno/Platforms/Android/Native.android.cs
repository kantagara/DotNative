namespace FniSlice.Uno;

/// <summary>Android platform code: the bytes of a packaged image, for Art to recolour.</summary>
internal static class Native
{
    // Uno packages image content as drawables named after the path: assets_icons_edit_png.
    public static byte[] ReadAsset(string path)
    {
        var context = global::Android.App.Application.Context;
        var name = string.Concat(
            ("Assets/" + path).Select(c =>
                char.IsAsciiLetterOrDigit(c) ? char.ToLowerInvariant(c) : '_'
            )
        );
        var id = context.Resources!.GetIdentifier(name, "drawable", context.PackageName);
        using var stream = context.Resources.OpenRawResource(id);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}
