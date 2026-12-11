using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI;

namespace FniSlice.Uno.Services;

/// <summary>Short message near the bottom of the screen that fades out after two seconds.</summary>
public static class Toast
{
    public static void Show(Grid host, string message)
    {
        var border = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(255, 50, 50, 50)),
            CornerRadius = new CornerRadius(22),
            Padding = new Thickness(20, 12, 20, 12),
            Margin = new Thickness(24, 0, 24, 120),
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Center,
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = message,
                FontFamily = (FontFamily)Application.Current.Resources["MediumFont"],
                FontSize = 14,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
            },
        };
        host.Children.Add(border);

        var fade = new DoubleAnimation
        {
            From = 1,
            To = 0,
            BeginTime = TimeSpan.FromSeconds(2),
            Duration = TimeSpan.FromMilliseconds(300),
        };
        Storyboard.SetTarget(fade, border);
        Storyboard.SetTargetProperty(fade, "Opacity");
        var story = new Storyboard();
        story.Children.Add(fade);
        story.Completed += (_, _) => host.Children.Remove(border);
        story.Begin();
    }
}
