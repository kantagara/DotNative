using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using FniSlice.Avalonia.Services;
using FniSlice.Avalonia.ViewModels;
using FniSlice.Avalonia.Views;

namespace FniSlice.Avalonia;

public partial class App : Application
{
    private ShellViewModel? shell;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is ISingleViewApplicationLifetime single)
        {
            shell = new ShellViewModel();
            single.MainView = new ShellView { DataContext = shell };
            // Opens Home when a token is stored, otherwise Landing. The language card shows on first launch.
            if (AppServices.ScrollBenchRequested)
                shell.StartScrollBench();
            else
                _ = shell.StartAsync();
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Hardware back button (Android): navigate inside the app first.</summary>
    public bool HandleBack() => shell?.Back() ?? false;
}
