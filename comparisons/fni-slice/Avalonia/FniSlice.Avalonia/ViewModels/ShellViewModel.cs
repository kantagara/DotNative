using Avalonia;
using Avalonia.Styling;
using FniSlice.Avalonia.Services;
using FniSlice.Shared;

namespace FniSlice.Avalonia.ViewModels;

/// <summary>Root view model: current page, back stack, toast, language, theme and the screen insets.</summary>
public sealed class ShellViewModel : ObservableObject
{
    private readonly Stack<object> backStack = new();
    private readonly JsonFileStore preferences;
    private object? current;
    private string toast = "";
    private bool toastVisible;
    private CancellationTokenSource? toastCts;
    private bool showLanguage;
    private double top;
    private double bottom;
    private double keyboard;

    public ShellViewModel()
    {
        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FniSlice"
        );
        preferences = JsonFileStore.Preferences(directory);
        Session = JsonFileStore.Session(directory);
        Auth = AuthServiceFactory.Create();
        Loc.Instance.Set(
            preferences.Get("selected_local") switch
            {
                "sr" => "sr",
                "ru" => "ru",
                _ => "en",
            }
        );
        ApplyTheme(preferences.Get("selected_theme"));
        SelectSr = new Command(() => SelectLanguage("sr"));
        SelectEn = new Command(() => SelectLanguage("en"));
        SelectRu = new Command(() => SelectLanguage("ru"));
        ApplyLanguage = new Command(() =>
        {
            ShowLanguage = false;
        });
    }

    public ISecureStore Session { get; }

    public IAuthService Auth { get; }

    public Command SelectSr { get; }

    public Command SelectEn { get; }

    public Command SelectRu { get; }

    public Command ApplyLanguage { get; }

    public bool IsSr => Loc.Instance.Lang == "sr";

    public bool IsEn => Loc.Instance.Lang == "en";

    public bool IsRu => Loc.Instance.Lang == "ru";

    public object? Current
    {
        get => current;
        private set => SetProperty(ref current, value);
    }

    public string Toast
    {
        get => toast;
        private set => SetProperty(ref toast, value);
    }

    public bool ToastVisible
    {
        get => toastVisible;
        private set => SetProperty(ref toastVisible, value);
    }

    /// <summary>The language card over Landing: first launch only.</summary>
    public bool ShowLanguage
    {
        get => showLanguage;
        private set => SetProperty(ref showLanguage, value);
    }

    public bool DarkMode
    {
        get => Application.Current?.ActualThemeVariant == ThemeVariant.Dark;
        set
        {
            preferences.Set("selected_theme", value ? "dark" : "light");
            ApplyTheme(value ? "dark" : "light");
            OnPropertyChanged();
        }
    }

    /// <summary>Status bar height.</summary>
    public double Top => top;

    /// <summary>Home indicator or navigation bar height.</summary>
    public double Bottom => bottom;

    /// <summary>The real app's SafeArea: top inset, and the larger of bottom inset and keyboard below.</summary>
    public Thickness SafeArea => new(0, top, 0, Math.Max(bottom, keyboard));

    public Thickness TopInset => new(0, top, 0, 0);

    public Thickness BottomInset => new(0, 0, 0, bottom);

    public double KeyboardAboveBottom => Math.Max(0, keyboard - bottom);

    public void SetInsets(double top, double bottom, double keyboard)
    {
        (this.top, this.bottom, this.keyboard) = (top, bottom, keyboard);
        OnPropertyChanged(string.Empty);
    }

    /// <summary>A stored theme wins; without one the app follows the system, as the real app does.</summary>
    private static void ApplyTheme(string? stored)
    {
        if (Application.Current is { } app)
            app.RequestedThemeVariant = stored switch
            {
                null => ThemeVariant.Default,
                "dark" => ThemeVariant.Dark,
                _ => ThemeVariant.Light,
            };
    }

    /// <summary>Opens Home when a session is stored, otherwise Landing (with the language card on first launch).</summary>
    public async Task StartAsync()
    {
        if (AppServices.ScrollBenchRequested)
        {
            Replace(new HomeViewModel(this));
            return;
        }
        var token = await Session.GetAsync("token");
        if (string.IsNullOrEmpty(token))
        {
            ShowLanguage = string.IsNullOrEmpty(preferences.Get("selected_local"));
            Replace(new LandingViewModel(this));
        }
        else
            Replace(new HomeViewModel(this));
    }

    /// <summary>Switches the whole UI at once and stores the choice.</summary>
    private void SelectLanguage(string lang)
    {
        preferences.Set("selected_local", lang);
        Loc.Instance.Set(lang);
        OnPropertyChanged(nameof(IsSr));
        OnPropertyChanged(nameof(IsEn));
        OnPropertyChanged(nameof(IsRu));
        (current as HomeViewModel)?.Relocalize();
    }

    public void Replace(object page)
    {
        backStack.Clear();
        Current = page;
    }

    public void Push(object page)
    {
        if (current is not null)
            backStack.Push(current);
        Current = page;
    }

    /// <summary>Returns false when there is nowhere to go back to (the platform may then exit).</summary>
    public bool Back()
    {
        if (backStack.Count == 0)
            return false;
        Current = backStack.Pop();
        return true;
    }

    /// <summary>A short text near the bottom that fades out after two seconds.</summary>
    /// <summary>The one toast for everything outside the seven screens.</summary>
    public void ShowNotInDemo() => ShowToast(SliceData.NotInDemo(Loc.Instance.Lang));

    public async void ShowToast(string text)
    {
        toastCts?.Cancel();
        var cts = toastCts = new CancellationTokenSource();
        Toast = text;
        ToastVisible = true;
        try
        {
            await Task.Delay(2000, cts.Token);
            ToastVisible = false;
        }
        catch (TaskCanceledException)
        {
            // A newer toast replaced this one.
        }
    }
}
