using FniSlice.Shared;
using FniSlice.Uno.Pages;
using FniSlice.Uno.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FniSlice.Uno;

public sealed partial class App : Application
{
    public const string ApplicationId = "com.fnislice.uno";

    public static Frame RootFrame { get; private set; } = null!;
    public static string Lang { get; set; } = "en";
    public static IKeyValueStore Preferences { get; } = new SettingsStore();
    public static ISecureStore Secure { get; } = new SecureStore();
    public static IAuthService Auth { get; } = AuthServiceFactory.Create();

    public App()
    {
        InitializeComponent();
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        Lang = Preferences.Get("lang") is "sr" ? "sr" : "en";

        var window = Window.Current ?? throw new InvalidOperationException("Uno did not create the main window.");
        RootFrame = new Frame();
        RootFrame.RequestedTheme = Preferences.Get("dark") == "0" ? ElementTheme.Light : ElementTheme.Dark;
        window.Content = RootFrame;
        window.Activate();

        // Benchmark mode: skip the language card and login, open Home signed in.
        if (ScrollBench.Requested(ApplicationId))
        {
            RootFrame.Navigate(typeof(HomePage));
            return;
        }

        var token = await Secure.GetAsync("token");
        RootFrame.Navigate(string.IsNullOrEmpty(token) ? typeof(LandingPage) : typeof(HomePage));
    }
}
