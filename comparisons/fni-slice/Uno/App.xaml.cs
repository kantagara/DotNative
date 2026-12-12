using FniSlice.Shared;
using FniSlice.Uno.Pages;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace FniSlice.Uno;

public sealed partial class App : Application
{
    public const string ApplicationId = "com.fnislice.uno";

    private static readonly string DataDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FniSlice"
    );

    private static Grid root = null!;
    private static Grid host = null!;

    public static Frame RootFrame { get; private set; } = null!;
    public static IKeyValueStore Preferences { get; } = JsonFileStore.Preferences(DataDirectory);
    public static ISecureStore Session { get; } = JsonFileStore.Session(DataDirectory);
    public static IAuthService Auth { get; } = AuthServiceFactory.Create();

    public static string Lang { get; private set; } = "en";
    public static bool Dark { get; private set; } = true;

    // The real screens size everything from the screen: w = width / 375, h = max(height, 700) / 812.
    // The whole UI is laid out 375 units wide and drawn scaled by w; VScale is h / w for the
    // lengths the real screens scale by h, and Px turns device points back into layout units.
    public static double Scale { get; private set; } = 1;
    public static double VScale { get; private set; } = 1;
    public static double Top { get; private set; }
    public static double Bottom { get; private set; }
    public static double Keyboard { get; private set; }

    public static event Action? LanguageChanged;
    public static event Action? ThemeChanged;
    public static event Action? InsetsChanged;

    public static Color Ink =>
        Dark ? Color.FromArgb(255, 217, 217, 217) : Color.FromArgb(255, 38, 38, 38);

    public App()
    {
        // A stored theme choice wins over the system; without one the system theme stays in charge.
        // Setting it here lets Uno style the status and navigation bars for it from the start.
        switch (Preferences.Get("selected_theme"))
        {
            case "dark":
                RequestedTheme = ApplicationTheme.Dark;
                break;
            case "light":
                RequestedTheme = ApplicationTheme.Light;
                break;
        }
        InitializeComponent();
        UnhandledException += (_, e) => Console.WriteLine("FNI_UNHANDLED " + e.Exception);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Lang =
            Preferences.Get("selected_local") is { } stored && Texts.Languages.Contains(stored)
                ? stored
                : "en";
        Dark = Preferences.Get("selected_theme") switch
        {
            "dark" => true,
            "light" => false,
            _ => RequestedTheme == ApplicationTheme.Dark,
        };

        var window =
            Window.Current
            ?? throw new InvalidOperationException("Uno did not create the main window.");
        RootFrame = new Frame();
        RootFrame.NavigationFailed += (_, e) => Console.WriteLine("FNI_NAVFAIL " + e.Exception);
        host = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            RequestedTheme = Dark ? ElementTheme.Dark : ElementTheme.Light,
        };
        host.Children.Add(RootFrame);
        root = new Grid();
        root.Children.Add(host);
        ApplyWindowColor();

        var started = false;
        root.SizeChanged += (_, _) =>
        {
            if (!Fit() || started)
                return;
            started = true;
            Start();
        };
        ApplicationView.GetForCurrentView().VisibleBoundsChanged += (_, _) => Fit();
        var pane = InputPane.GetForCurrentView();
        pane.Showing += (_, e) =>
        {
            e.EnsuredFocusedElementInView = true;
            Keyboard = e.OccludedRect.Height / Scale;
            InsetsChanged?.Invoke();
        };
        pane.Hiding += (_, _) =>
        {
            Keyboard = 0;
            InsetsChanged?.Invoke();
        };

        // The system back button or gesture goes back one screen.
        Windows.UI.Core.SystemNavigationManager.GetForCurrentView().BackRequested += (_, e) =>
        {
            if (!RootFrame.CanGoBack)
                return;
            RootFrame.GoBack();
            e.Handled = true;
        };

        window.Content = root;
#if __DESKTOP__
        // The desktop head opens at the iPhone-like portrait size the iOS screens are laid out for.
        window.Title = "FNI Slice";
        window.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(430, 932));
#endif
        window.Activate();
    }

    private static async void Start()
    {
        // Benchmark mode: skip the language card and login, open Home signed in.
        if (ScrollBench.Requested(ApplicationId))
        {
            RootFrame.Navigate(typeof(HomePage));
            return;
        }
        var token = await Session.GetAsync("token");
        RootFrame.Navigate(string.IsNullOrEmpty(token) ? typeof(LandingPage) : typeof(HomePage));
    }

    private static bool Fit()
    {
        var width = root.ActualWidth;
        var height = root.ActualHeight;
        if (width <= 0 || height <= 0)
            return false;
        Scale = width / 375;
        VScale = Math.Max(height, 700) / 812 / Scale;
        var visible = ApplicationView.GetForCurrentView().VisibleBounds;
        var bounds = Window.Current!.Bounds;
        if (visible.Height > 0)
        {
            Top = Math.Max(0, visible.Top - bounds.Top) / Scale;
            Bottom = Math.Max(0, bounds.Bottom - visible.Bottom) / Scale;
        }
        host.Width = 375;
        host.Height = height / Scale;
        host.RenderTransform = new ScaleTransform { ScaleX = Scale, ScaleY = Scale };
        InsetsChanged?.Invoke();
        return true;
    }

    /// <summary>A brush from App.xaml: the current theme's, or one of the fixed ones.</summary>
    public static Brush Brush(string key)
    {
        var resources = Current.Resources;
        var theme = (ResourceDictionary)resources.ThemeDictionaries[Dark ? "Default" : "Light"];
        return (Brush)(theme.TryGetValue(key, out var themed) ? themed : resources[key]);
    }

    /// <summary>Device points as layout units, for the few lengths the real screens do not scale.</summary>
    public static double Px(double points) => points / Scale;

    public static void SetLanguage(string code)
    {
        Preferences.Set("selected_local", code);
        if (Lang == code)
            return;
        Lang = code;
        LanguageChanged?.Invoke();
    }

    public static void SetDark(bool dark)
    {
        Preferences.Set("selected_theme", dark ? "dark" : "light");
        Dark = dark;
        host.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        ApplyWindowColor();
        Native.SetSystemBars(dark);
        ThemeChanged?.Invoke();
    }

    public static async Task SignInAsync(string email, string password)
    {
        var token = await Auth.SignInAsync(email, password);
        await Session.SetAsync("token", token);
        RootFrame.Navigate(typeof(HomePage));
        RootFrame.BackStack.Clear();
    }

    public static void SignOut()
    {
        Session.Remove("token");
        RootFrame.Navigate(typeof(LandingPage));
        RootFrame.BackStack.Clear();
    }

    /// <summary>The one toast for everything the seven screens link to but the slice leaves out.</summary>
    public static void NotInDemo() => Toast(SliceData.NotInDemo(Lang));

    /// <summary>A short message near the bottom that fades after two seconds.</summary>
    public static void Toast(string message) => Services.Toast.Show(root, message);

    private static void ApplyWindowColor() =>
        root.Background = new SolidColorBrush(
            Dark ? Color.FromArgb(255, 13, 13, 13) : Color.FromArgb(255, 255, 255, 255)
        );
}
