using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FniSlice.Uno.Controls;

/// <summary>Language picker card: Srpski, English, Русский. Raises Applied with "sr", "en" or "ru".</summary>
public sealed partial class LanguageCard : UserControl
{
    private string selected = "en";

    public event EventHandler<string>? Applied;

    public LanguageCard()
    {
        InitializeComponent();
        Select(App.Lang);
    }

    private void OnPick(object sender, RoutedEventArgs e) => Select((string)((Button)sender).Tag);

    private void Select(string code)
    {
        selected = code;
        var primary = (Brush)Application.Current.Resources["PrimaryBrush"];
        var none = new SolidColorBrush(Colors.Transparent);
        SrRing.Stroke = code == "sr" ? primary : none;
        EnRing.Stroke = code == "en" ? primary : none;
        RuRing.Stroke = code == "ru" ? primary : none;
    }

    private void OnApply(object sender, RoutedEventArgs e) => Applied?.Invoke(this, selected);
}
