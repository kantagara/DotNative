using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using FniSlice.Avalonia.ViewModels;

namespace FniSlice.Avalonia.Views;

/// <summary>Language picker card. Its DataContext is the ShellViewModel.</summary>
public partial class LanguageCard : UserControl
{
    public LanguageCard()
    {
        AvaloniaXamlLoader.Load(this);
        DataContextChanged += (_, _) =>
        {
            if (DataContext is ShellViewModel shell)
                shell.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(ShellViewModel.PendingLang))
                        UpdateRings(shell.PendingLang);
                };
            UpdateRings((DataContext as ShellViewModel)?.PendingLang ?? "en");
        };
    }

    private void OnLanguageClick(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Button { Tag: string code } && DataContext is ShellViewModel shell)
            shell.PendingLang = code;
    }

    private void OnApply(object? sender, global::Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is ShellViewModel shell)
            shell.ApplyLanguageCommand.Execute(null);
    }

    /// <summary>The selected flag gets a primary-colour ring.</summary>
    private void UpdateRings(string selected)
    {
        Ring("sr", "SrRing", selected);
        Ring("en", "EnRing", selected);
        Ring("ru", "RuRing", selected);
    }

    private void Ring(string code, string name, string selected)
    {
        if (this.FindControl<Border>(name) is { } ring)
            ring.BorderBrush = code == selected ? new SolidColorBrush(Color.Parse("#3C5EF5")) : Brushes.Transparent;
    }
}
