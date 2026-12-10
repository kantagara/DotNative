using CoreGraphics;
using Foundation;
using Security;
using UIKit;

namespace FniSlice.Uno;

/// <summary>iOS platform code: Keychain for the session token, UIActivityViewController for share.</summary>
internal static class Native
{
    private const string Service = "com.fnislice.uno";

    private static SecRecord Query(string key) => new(SecKind.GenericPassword) { Service = Service, Account = key };

    public static string? SecureRead(string key)
    {
        var record = SecKeyChain.QueryAsRecord(Query(key), out var code);
        return code == SecStatusCode.Success && record?.ValueData is { } data
            ? NSString.FromData(data, NSStringEncoding.UTF8)?.ToString()
            : null;
    }

    public static void SecureWrite(string key, string value)
    {
        SecureDelete(key);
        SecKeyChain.Add(new SecRecord(SecKind.GenericPassword)
        {
            Service = Service,
            Account = key,
            ValueData = NSData.FromString(value),
            Accessible = SecAccessible.AfterFirstUnlockThisDeviceOnly,
        });
    }

    public static void SecureDelete(string key) => SecKeyChain.Remove(Query(key));

    public static void ShareText(string text)
    {
        var controller = new UIActivityViewController(new NSObject[] { new NSString(text) }, null);
        var root = UIApplication.SharedApplication.ConnectedScenes
            .OfType<UIWindowScene>()
            .SelectMany(scene => scene.Windows)
            .FirstOrDefault(window => window.IsKeyWindow)?.RootViewController;
        while (root?.PresentedViewController is { } presented)
            root = presented;
        if (controller.PopoverPresentationController is { } popover && root?.View is { } view)
        {
            popover.SourceView = view;
            popover.SourceRect = new CGRect(view.Bounds.Width / 2, view.Bounds.Height / 2, 1, 1);
        }
        root?.PresentViewController(controller, true, null);
    }
}
