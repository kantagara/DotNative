using Foundation;

namespace FniSlice.Uno;

/// <summary>iOS platform code: the bytes of a bundled image, for Art to recolour.</summary>
internal static class Native
{
    public static byte[] ReadAsset(string path) =>
        File.ReadAllBytes(Path.Combine(NSBundle.MainBundle.BundlePath, "Assets", path));
}
