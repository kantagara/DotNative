namespace FniSlice.Uno;

/// <summary>Desktop platform code: the bytes of a bundled image, for Art to recolour.</summary>
internal static class Native
{
    public static byte[] ReadAsset(string path) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", path));

    public static void SetSystemBars(bool dark) { }
}
