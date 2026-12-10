using FniSlice.Shared;

namespace FniSlice.Maui.Services;

/// <summary>App-wide state: preferences, session, sign-ups and chat history. Created once in App.</summary>
public sealed class AppState
{
	public const string TokenKey = "token";
	public const string LanguageKey = "selected_local";
	public const string DarkModeKey = "dark_mode";

	public AppState(IKeyValueStore prefs, ISecureStore secure, IAuthService auth)
	{
		Prefs = prefs;
		Secure = secure;
		Auth = auth;
		Lang = prefs.Get("lang") == "sr" ? "sr" : "en";
	}

	public IKeyValueStore Prefs { get; }
	public ISecureStore Secure { get; }
	public IAuthService Auth { get; }

	/// <summary>"en" or "sr". Russian is stored as the choice but the shared strings have no Russian.</summary>
	public string Lang { get; private set; }

	public bool LanguageChosen => Prefs.Get(LanguageKey) is not null;

	public bool DarkMode => Prefs.Get(DarkModeKey) != "0";

	/// <summary>Game ids the user signed up for in this run (not persisted).</summary>
	public HashSet<int> SignedUp { get; } = new();

	/// <summary>Photo picked on the Profile tab (kept for this app session only).</summary>
	public string? PhotoPath { get; set; }

	/// <summary>Messages per chat id, created from SliceData on first open and extended by sending.</summary>
	private readonly Dictionary<int, List<ChatMessage>> _messages = new();

	public List<ChatMessage> MessagesFor(Chat chat)
	{
		if (!_messages.TryGetValue(chat.Id, out var list))
		{
			list = SliceData.Messages(chat).ToList();
			_messages[chat.Id] = list;
		}
		return list;
	}

	public void SetLanguage(string code)
	{
		Prefs.Set(LanguageKey, code);
		Lang = code == "sr" ? "sr" : "en";
		Prefs.Set("lang", Lang);
	}

	public void SetDarkMode(bool on) => Prefs.Set(DarkModeKey, on ? "1" : "0");

	public string T(string key) => Strings.Get(key, Lang);
}
