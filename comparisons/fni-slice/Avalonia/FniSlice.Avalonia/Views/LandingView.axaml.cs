using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using FniSlice.Avalonia.Services;

namespace FniSlice.Avalonia.Views;

/// <summary>Landing: six round photos orbit the logo, moved by a slow timer.</summary>
public partial class LandingView : UserControl
{
    private const double OuterRadiusX = 180;
    private const double OuterRadiusY = 160;
    private const double InnerRadius = 120;
    private const double Center = 190;
    private const double PhotoSize = 96;

    private readonly List<Control> photos = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private double phase;

    public LandingView()
    {
        AvaloniaXamlLoader.Load(this);
        var orbit = this.FindControl<Canvas>("Orbit")!;
        for (var i = 1; i <= 6; i++)
        {
            var photo = new Ellipse
            {
                Width = PhotoSize,
                Height = PhotoSize,
                Fill = new ImageBrush(AppAssets.Load($"images/landing_circle_{i}.png")) { Stretch = Stretch.UniformToFill },
            };
            photos.Add(photo);
            orbit.Children.Add(photo);
        }
        timer.Tick += (_, _) => Move();
        Loaded += (_, _) => timer.Start();
        Unloaded += (_, _) => timer.Stop();
        Move();
    }

    private void Move()
    {
        phase += 0.006;
        for (var i = 0; i < photos.Count; i++)
        {
            var angle = phase + i * Math.PI / 3;
            // Even photos ride the outer ring, odd photos the inner ring.
            var (rx, ry) = i % 2 == 0 ? (OuterRadiusX, OuterRadiusY) : (InnerRadius, InnerRadius);
            var x = Center + rx * Math.Cos(angle);
            var y = Center + ry * Math.Sin(angle);
            Canvas.SetLeft(photos[i], x - PhotoSize / 2);
            Canvas.SetTop(photos[i], y - PhotoSize / 2);
        }
    }
}
