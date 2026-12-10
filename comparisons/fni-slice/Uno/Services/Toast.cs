using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FniSlice.Uno.Services;

/// <summary>Short message at the bottom of a screen, removed after 2 seconds (the demo's stand-in for toasts).</summary>
public static class Toast
{
    public static void Show(Grid host, string message)
    {
        var text = new TextBlock
        {
            Text = message,
            FontFamily = (FontFamily)Application.Current.Resources["RegularFont"],
            FontSize = 15,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0xD9, 0xD9, 0xD9)),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };
        var border = new Border
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0x25, 0x25, 0x25)),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(16, 12, 16, 12),
            Margin = new Thickness(24, 0, 24, 110),
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = text,
        };
        host.Children.Add(border);

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            host.Children.Remove(border);
        };
        timer.Start();
    }
}
