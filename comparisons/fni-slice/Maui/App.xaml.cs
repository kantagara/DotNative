using FniSlice.Maui.Services;
using FniSlice.Maui.Views;
using FniSlice.Shared;

namespace FniSlice.Maui;

public partial class App : Application
{
    public const string AppId = "com.fnislice.maui";

    public readonly AppState State;

    public App()
    {
        InitializeComponent();
        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FniSlice"
        );
        State = new AppState(
            JsonFileStore.Preferences(directory),
            JsonFileStore.Session(directory),
            AuthServiceFactory.Create()
        );
        ApplyTheme(State.DarkMode);
        // Until the Dark mode switch is used the app follows the system theme, also while it runs.
        RequestedThemeChanged += (_, _) =>
        {
            if (
                State.Prefs.Get(AppState.DarkModeKey) is not null
                || State.DarkMode == Theme.Dark
                || Windows.Count == 0
            )
                return;
            ApplyTheme(State.DarkMode);
            var signedIn = !string.IsNullOrEmpty(State.Session.Get(AppState.TokenKey));
            ReplaceRoot(signedIn ? new HomePage(State) : new LandingPage(State));
        };
        // Android: the page is resized above the keyboard instead of being pushed up as a whole.
        Microsoft.Maui.Controls.PlatformConfiguration.AndroidSpecific.Application.SetWindowSoftInputModeAdjust(
            this,
            Microsoft
                .Maui
                .Controls
                .PlatformConfiguration
                .AndroidSpecific
                .WindowSoftInputModeAdjust
                .Resize
        );
    }

    public void ApplyTheme(bool dark)
    {
        Theme.Dark = dark;
        UserAppTheme =
            State.Prefs.Get(AppState.DarkModeKey) is null ? AppTheme.Unspecified
            : dark ? AppTheme.Dark
            : AppTheme.Light;
#if ANDROID
        // Dark status and navigation bar icons on the light theme.
        if (Platform.CurrentActivity?.Window is { } window)
        {
            var bars = AndroidX.Core.View.WindowCompat.GetInsetsController(
                window,
                window.DecorView
            )!;
            bars.AppearanceLightStatusBars = bars.AppearanceLightNavigationBars = !dark;
        }
#endif
    }

    /// <summary>Replaces the whole stack with one root page (sign-in, sign-out, language or theme change).</summary>
    public void ReplaceRoot(Page page) => Windows[0].Page = new NavigationPage(page);

    /// <summary>Opens Home when a session exists, otherwise Landing. The scroll benchmark opens Home and stores nothing.</summary>
    protected override Window CreateWindow(IActivationState? activationState)
    {
        var display = DeviceDisplay.Current.MainDisplayInfo;
#if MACCATALYST
        // The display is the whole Mac screen; the app lives in a fixed iPhone-sized window.
        Ui.Measure(430, 932);
#else
        Ui.Measure(display.Width / display.Density, display.Height / display.Density);
#endif
        var signedIn =
            ScrollBench.Requested(AppId)
            || !string.IsNullOrEmpty(State.Session.Get(AppState.TokenKey));
        var window = new Window(
            new NavigationPage(signedIn ? new HomePage(State) : new LandingPage(State))
        );
#if MACCATALYST
        // Same logical size as the iPhone layout.
        window.Width = window.MinimumWidth = window.MaximumWidth = 430;
        window.Height = window.MinimumHeight = window.MaximumHeight = 932;
#endif
        window.Created += (_, _) => ApplyTheme(State.DarkMode);
        return window;
    }
}
