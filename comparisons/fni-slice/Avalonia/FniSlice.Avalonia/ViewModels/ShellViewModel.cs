using Avalonia;
using Avalonia.Styling;
using FniSlice.Avalonia.Services;
using FniSlice.Shared;

namespace FniSlice.Avalonia.ViewModels;

/// <summary>Root view model: current page, a back stack, the toast, the language card and the theme.</summary>
public sealed class ShellViewModel : ObservableObject
{
    private readonly Stack<object> backStack = new();
    private object? current;
    private string? toast;
    private CancellationTokenSource? toastCts;
    private bool showLanguage;
    private string pendingLang = "en";
    private string lang = "en";
    private bool darkMode = true;

    public ShellViewModel()
    {
        Platform = AppServices.Platform ?? throw new InvalidOperationException("Platform services not set.");
        Auth = AuthServiceFactory.Create();
        lang = Platform.Preferences.Get("lang") ?? "en";
        pendingLang = lang;
        darkMode = Platform.Preferences.Get("dark") != "false";
        showLanguage = Platform.Preferences.Get("langChosen") != "true";
        ApplyTheme();
        ApplyLanguageCommand = new Command(ApplyLanguage);
    }

    public IPlatformServices Platform { get; }

    public IAuthService Auth { get; }

    /// <summary>"en", "sr" or "ru". Only Shared strings (sport names) have a Serbian translation.</summary>
    public string Lang => lang;

    public Command ApplyLanguageCommand { get; }

    public object? Current
    {
        get => current;
        private set => SetProperty(ref current, value);
    }

    public string? Toast
    {
        get => toast;
        private set => SetProperty(ref toast, value);
    }

    public bool ShowLanguage
    {
        get => showLanguage;
        set => SetProperty(ref showLanguage, value);
    }

    /// <summary>The language picked in the card, committed by Apply.</summary>
    public string PendingLang
    {
        get => pendingLang;
        set => SetProperty(ref pendingLang, value);
    }

    public bool DarkMode
    {
        get => darkMode;
        set
        {
            if (SetProperty(ref darkMode, value))
            {
                Platform.Preferences.Set("dark", value ? "true" : "false");
                ApplyTheme();
            }
        }
    }

    public bool CanGoBack => backStack.Count > 0;

    private void ApplyTheme()
    {
        if (Application.Current is { } app)
            app.RequestedThemeVariant = darkMode ? ThemeVariant.Dark : ThemeVariant.Light;
    }

    /// <summary>Opens Home when a token exists, otherwise Landing.</summary>
    public async Task StartAsync()
    {
        var token = await Platform.SecureStore.GetAsync("token");
        Replace(string.IsNullOrEmpty(token) ? new LandingViewModel(this) : new HomeViewModel(this));
    }

    /// <summary>Scroll benchmark: no language card, no login; Home opens on the games tab.</summary>
    public void StartScrollBench()
    {
        ShowLanguage = false;
        Replace(new HomeViewModel(this));
    }

    public void OpenLanguage()
    {
        PendingLang = lang;
        ShowLanguage = true;
    }

    private void ApplyLanguage()
    {
        lang = PendingLang;
        Platform.Preferences.Set("lang", lang);
        Platform.Preferences.Set("langChosen", "true");
        ShowLanguage = false;
        OnPropertyChanged(nameof(Lang));
    }

    public void Replace(object page)
    {
        backStack.Clear();
        Current = page;
        OnPropertyChanged(nameof(CanGoBack));
    }

    public void Push(object page)
    {
        if (current is not null)
            backStack.Push(current);
        Current = page;
        OnPropertyChanged(nameof(CanGoBack));
    }

    /// <summary>Returns false when there is nowhere to go back to (the platform may then exit).</summary>
    public bool Back()
    {
        if (backStack.Count == 0)
            return false;
        Current = backStack.Pop();
        OnPropertyChanged(nameof(CanGoBack));
        return true;
    }

    public async void ShowToast(string text)
    {
        toastCts?.Cancel();
        var cts = toastCts = new CancellationTokenSource();
        Toast = text;
        try
        {
            await Task.Delay(1800, cts.Token);
            Toast = null;
        }
        catch (TaskCanceledException)
        {
            // A newer toast replaced this one.
        }
    }
}
