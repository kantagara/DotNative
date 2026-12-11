using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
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
            // ShellView opens the first page (Home with a stored session, otherwise Landing) once it knows its size.
            single.MainView = new ShellView { DataContext = shell };
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Hardware back button (Android): navigate inside the app first.</summary>
    public bool HandleBack() => shell?.Back() ?? false;
}
