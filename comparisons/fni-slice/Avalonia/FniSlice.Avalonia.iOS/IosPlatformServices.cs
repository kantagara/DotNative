using Foundation;
using FniSlice.Avalonia.Services;
using FniSlice.Shared;
using Security;
using UIKit;

namespace FniSlice.Avalonia.iOS;

/// <summary>iOS implementations: NSUserDefaults, Keychain, Apple Maps URL, UIActivityViewController.</summary>
public sealed class IosPlatformServices : IPlatformServices
{
    private const string KeychainService = "com.fnislice.avalonia";

    public IKeyValueStore Preferences { get; } = new UserDefaultsStore();

    public ISecureStore SecureStore { get; } = new KeychainStore();

    public Task<bool> OpenMapsAsync(double latitude, double longitude, string label)
    {
        var lat = latitude.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var lon = longitude.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var url = new NSUrl($"https://maps.apple.com/?ll={lat},{lon}&q={Uri.EscapeDataString(label)}");
        var tcs = new TaskCompletionSource<bool>();
        UIApplication.SharedApplication.OpenUrl(url, new NSDictionary(), ok => tcs.TrySetResult(ok));
        return tcs.Task;
    }

    public Task ShareTextAsync(string text)
    {
        var sheet = new UIActivityViewController(new NSObject[] { new NSString(text) }, null);
        var root = UIApplication.SharedApplication.KeyWindow?.RootViewController;
        while (root?.PresentedViewController is { } presented)
            root = presented;
        root?.PresentViewController(sheet, true, null);
        return Task.CompletedTask;
    }

    private sealed class UserDefaultsStore : IKeyValueStore
    {
        public string? Get(string key) => NSUserDefaults.StandardUserDefaults.StringForKey(key);

        public void Set(string key, string value)
        {
            NSUserDefaults.StandardUserDefaults.SetString(value, key);
            NSUserDefaults.StandardUserDefaults.Synchronize();
        }
    }

    private sealed class KeychainStore : ISecureStore
    {
        private static SecRecord Query(string key) => new(SecKind.GenericPassword)
        {
            Service = KeychainService,
            Account = key,
        };

        public Task<string?> GetAsync(string key)
        {
            var record = SecKeyChain.QueryAsRecord(Query(key), out var status);
            return Task.FromResult(status == SecStatusCode.Success ? record?.ValueData?.ToString() : null);
        }

        public Task SetAsync(string key, string value)
        {
            Remove(key);
            SecKeyChain.Add(new SecRecord(SecKind.GenericPassword)
            {
                Service = KeychainService,
                Account = key,
                ValueData = NSData.FromString(value),
                Accessible = SecAccessible.AfterFirstUnlockThisDeviceOnly,
            });
            return Task.CompletedTask;
        }

        public void Remove(string key) => SecKeyChain.Remove(Query(key));
    }
}
