using FniSlice.Uno.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace FniSlice.Uno.Controls;

/// <summary>
/// First-launch language panel. Tapping a flag switches the whole app at once and stores the
/// choice; Apply closes the panel.
/// </summary>
public sealed partial class LanguageCard : UserControl
{
    public event EventHandler? Applied;

    public LanguageCard()
    {
        InitializeComponent();
        var side = App.Px(24) + 16;
        Card.Padding = new Thickness(side, App.Px(16) + 16, side, side);
        Card.CornerRadius = new CornerRadius(App.Px(28));
        Refresh();
    }

    public void Refresh()
    {
        Scroll.MaxHeight = Math.Max(
            App.Px(200),
            App.Px(RootHeight) - App.Top - App.Bottom - App.Px(32)
        );
        Title.Text = L.Get("chooseLanguage");
        ApplyText.Text = L.Get("apply");
        SrRing.Opacity = App.Lang == "sr" ? 1 : 0;
        EnRing.Opacity = App.Lang == "en" ? 1 : 0;
        RuRing.Opacity = App.Lang == "ru" ? 1 : 0;
    }

    private static double RootHeight => Window.Current?.Bounds.Height ?? 812;

    private void OnPick(object sender, RoutedEventArgs e)
    {
        App.SetLanguage((string)((Button)sender).Tag);
        Refresh();
    }

    private void OnApply(object sender, RoutedEventArgs e) =>
        Applied?.Invoke(this, EventArgs.Empty);
}
