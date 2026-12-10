using Android.Content;
using AndroidX.Security.Crypto;

namespace FniSlice.Uno;

/// <summary>Android platform code: EncryptedSharedPreferences for the session token, ACTION_SEND chooser for share.</summary>
internal static class Native
{
    private const string PrefsName = "fni_secure";
    private static ISharedPreferences? prefs;

    private static ISharedPreferences Prefs => prefs ??= EncryptedSharedPreferences.Create(
        global::Android.App.Application.Context,
        PrefsName,
        new MasterKey.Builder(global::Android.App.Application.Context).SetKeyScheme(MasterKey.KeyScheme.Aes256Gcm).Build(),
        EncryptedSharedPreferences.PrefKeyEncryptionScheme.Aes256Siv,
        EncryptedSharedPreferences.PrefValueEncryptionScheme.Aes256Gcm)!;

    public static string? SecureRead(string key) => Prefs.GetString(key, null);

    public static void SecureWrite(string key, string value) => Prefs.Edit()!.PutString(key, value)!.Apply();

    public static void SecureDelete(string key) => Prefs.Edit()!.Remove(key)!.Apply();

    public static void ShareText(string text)
    {
        var send = new Intent(Intent.ActionSend).SetType("text/plain").PutExtra(Intent.ExtraText, text);
        var chooser = Intent.CreateChooser(send, "Share")!.AddFlags(ActivityFlags.NewTask);
        global::Android.App.Application.Context.StartActivity(chooser);
    }
}
