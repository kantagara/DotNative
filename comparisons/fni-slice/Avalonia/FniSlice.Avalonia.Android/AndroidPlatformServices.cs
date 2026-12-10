using System.Globalization;
using Android.App;
using Android.Content;
using Android.Content.PM;
using AndroidX.Security.Crypto;
using AndroidUri = Android.Net.Uri;
using FniSlice.Avalonia.Services;
using FniSlice.Shared;

namespace FniSlice.Avalonia.Android;

/// <summary>Android implementations: SharedPreferences, EncryptedSharedPreferences, geo: intent, share chooser.</summary>
public sealed class AndroidPlatformServices : IPlatformServices
{
    public AndroidPlatformServices()
    {
        Preferences = new PrefsStore(() => Application.Context.GetSharedPreferences("fni_prefs", FileCreationMode.Private)!);
        SecureStore = new PrefsStore(EncryptedPrefs.Get);
    }

    public IKeyValueStore Preferences { get; }

    public ISecureStore SecureStore { get; }

    public Task<bool> OpenMapsAsync(double latitude, double longitude, string label)
    {
        var lat = latitude.ToString(CultureInfo.InvariantCulture);
        var lon = longitude.ToString(CultureInfo.InvariantCulture);
        var uri = AndroidUri.Parse($"geo:{lat},{lon}?q={lat},{lon}({AndroidUri.Encode(label)})");
        var intent = new Intent(Intent.ActionView, uri).AddFlags(ActivityFlags.NewTask);
        try
        {
            Application.Context.StartActivity(intent);
            return Task.FromResult(true);
        }
        catch (ActivityNotFoundException)
        {
            return Task.FromResult(false);
        }
    }

    public Task ShareTextAsync(string text)
    {
        var send = new Intent(Intent.ActionSend).SetType("text/plain").PutExtra(Intent.ExtraText, text);
        var chooser = Intent.CreateChooser(send, "Share")!.AddFlags(ActivityFlags.NewTask);
        Application.Context.StartActivity(chooser);
        return Task.CompletedTask;
    }

    /// <summary>One store for both interfaces; SharedPreferences is synchronous, so the async members complete immediately.</summary>
    private sealed class PrefsStore(Func<ISharedPreferences> prefs)
        : IKeyValueStore, ISecureStore
    {
        public string? Get(string key) => prefs().GetString(key, null);

        public void Set(string key, string value) => prefs().Edit()!.PutString(key, value)!.Apply();

        public Task<string?> GetAsync(string key) => Task.FromResult(Get(key));

        public Task SetAsync(string key, string value)
        {
            Set(key, value);
            return Task.CompletedTask;
        }

        public void Remove(string key) => prefs().Edit()!.Remove(key)!.Apply();
    }

    private static class EncryptedPrefs
    {
        private static ISharedPreferences? instance;

        public static ISharedPreferences Get() => instance ??= Create();

        private static ISharedPreferences Create()
        {
            var masterKey = new MasterKey.Builder(Application.Context)
                .SetKeyScheme(MasterKey.KeyScheme.Aes256Gcm)
                .Build();
            return EncryptedSharedPreferences.Create(
                Application.Context,
                "fni_secure",
                masterKey,
                EncryptedSharedPreferences.PrefKeyEncryptionScheme.Aes256Siv,
                EncryptedSharedPreferences.PrefValueEncryptionScheme.Aes256Gcm)!;
        }
    }
}
