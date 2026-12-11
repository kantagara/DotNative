using Foundation;

namespace FniSlice.Uno;

/// <summary>iOS platform code: the bytes of a bundled image, for Art to recolour.</summary>
internal static class Native
{
    public static byte[] ReadAsset(string path) =>
        File.ReadAllBytes(Path.Combine(NSBundle.MainBundle.BundlePath, "Assets", path));

    /// <summary>Makes the status bar text dark on a light page and light on a dark one.</summary>
    public static void SetSystemBars(bool dark)
    {
        foreach (var scene in UIKit.UIApplication.SharedApplication.ConnectedScenes)
        {
            if (scene is not UIKit.UIWindowScene windowScene)
                continue;
            foreach (var window in windowScene.Windows)
                window.OverrideUserInterfaceStyle = dark
                    ? UIKit.UIUserInterfaceStyle.Dark
                    : UIKit.UIUserInterfaceStyle.Light;
        }
    }
}
