using FniSlice.Shared;

namespace FniSlice.Maui.Services;

/// <summary>App-wide state: preferences and session (games and chats live in Shared SliceStore). Created once in App.</summary>
public sealed class AppState(JsonFileStore prefs, JsonFileStore session, IAuthService auth)
{
    public const string TokenKey = "token";
    public const string LanguageKey = "selected_local";
    public const string DarkModeKey = "dark_mode";

    public IKeyValueStore Prefs { get; } = prefs;
    public JsonFileStore Session { get; } = session;
    public IAuthService Auth { get; } = auth;

    /// <summary>"en", "sr" or "ru".</summary>
    public string Lang { get; private set; } =
        prefs.Get(LanguageKey) is { } stored && Texts.Languages.Contains(stored) ? stored : "en";

    public bool LanguageChosen => Prefs.Get(LanguageKey) is not null;

    /// <summary>The stored Dark mode choice; the system theme until the switch has been used.</summary>
    public bool DarkMode =>
        Prefs.Get(DarkModeKey) is { } stored
            ? stored == "1"
            : AppInfo.Current.RequestedTheme == AppTheme.Dark;

    public void SetLanguage(string code)
    {
        Lang = code;
        Prefs.Set(LanguageKey, code);
    }

    public void SetDarkMode(bool on) => Prefs.Set(DarkModeKey, on ? "1" : "0");

    /// <summary>The real app's text for an ARB key in the current language.</summary>
    public string T(string key) => Texts.Get(key, Lang);
}
