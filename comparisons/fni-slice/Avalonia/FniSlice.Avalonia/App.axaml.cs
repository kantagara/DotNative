using Avalonia;
using Avalonia.Controls;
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
        else if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            shell = new ShellViewModel();
            // macOS head: an iPhone-sized window (430x932 points), not smaller.
            desktop.MainWindow = new Window
            {
                Title = "FNI Slice",
                Width = 430,
                Height = 932,
                MinWidth = 430,
                MinHeight = 932,
                Content = new ShellView { DataContext = shell },
            };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
