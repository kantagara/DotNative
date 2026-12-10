using FniSlice.Maui.Services;
using FniSlice.Maui.Views;
using FniSlice.Shared;

namespace FniSlice.Maui;

public partial class App : Application
{
	public const string AppId = "com.fnislice.maui";

	public readonly AppState State = new(new MauiKeyValueStore(), new MauiSecureStore(), AuthServiceFactory.Create());

	public App()
	{
		InitializeComponent();
		ApplyTheme(State.DarkMode);
	}

	/// <summary>Dark colours from FniTheme.Dark. Setting the resources refreshes every DynamicResource binding.</summary>
	public static readonly IReadOnlyDictionary<string, string> DarkColors = new Dictionary<string, string>
	{
		["Background"] = "#0D0D0D",
		["SecondaryBackground"] = "#161616",
		["Surface"] = "#252525",
		["TextColor"] = "#D9D9D9",
		["MutedText"] = "#A0A0A0",
		["ErrorColor"] = "#EE6D6D",
		["CardBackground"] = "#0D0D0D",
		["Divider"] = "#3A3A3A",
		["BubbleIn"] = "#252525",
		["AvatarFill"] = "#D9D9D9",
		["AvatarText"] = "#FFFFFF",
		["TabBar"] = "#252525",
	};

	public static readonly IReadOnlyDictionary<string, string> LightColors = new Dictionary<string, string>
	{
		["Background"] = "#FFFFFF",
		["SecondaryBackground"] = "#F5F6F7",
		["Surface"] = "#F6F6F6",
		["TextColor"] = "#262626",
		["MutedText"] = "#6E6E6E",
		["ErrorColor"] = "#B83737",
		["CardBackground"] = "#FFFFFF",
		["Divider"] = "#D0D0D0",
		["BubbleIn"] = "#F6F6F6",
		["AvatarFill"] = "#D9D9D9",
		["AvatarText"] = "#262626",
		["TabBar"] = "#F6F6F6",
	};

	public void ApplyTheme(bool dark)
	{
		UserAppTheme = dark ? AppTheme.Dark : AppTheme.Light;
		foreach (var (key, hex) in dark ? DarkColors : LightColors)
			Resources[key] = Color.FromArgb(hex);
	}

	/// <summary>Replaces the whole stack with one root page (after sign-in, sign-out, and so on).</summary>
	public void ReplaceRoot(Page page)
	{
		NavigationPage.SetHasNavigationBar(page, false);
		Windows[0].Page = new NavigationPage(page);
	}

	protected override Window CreateWindow(IActivationState? activationState)
	{
		var window = new Window(new ContentPage());
		_ = ChooseRootAsync(window);
		return window;
	}

	/// <summary>Opens Home when a session exists, otherwise Landing. The scroll benchmark skips both gates.</summary>
	private async Task ChooseRootAsync(Window window)
	{
		if (ScrollBench.Requested(AppId))
		{
			// Benchmark runs open Home directly and write nothing to storage.
			var home = new HomePage(State, startOnGames: true);
			NavigationPage.SetHasNavigationBar(home, false);
			window.Page = new NavigationPage(home);
			return;
		}

		string? token;
		try
		{
			token = await State.Secure.GetAsync(AppState.TokenKey);
		}
		catch (Exception)
		{
			token = null;
		}

		Page root = string.IsNullOrEmpty(token) ? new LandingPage(State) : new HomePage(State, startOnGames: true);
		NavigationPage.SetHasNavigationBar(root, false);
		window.Page = new NavigationPage(root);
	}
}
