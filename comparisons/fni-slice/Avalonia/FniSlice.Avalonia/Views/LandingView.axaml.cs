using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using FniSlice.Avalonia.Services;

namespace FniSlice.Avalonia.Views;

/// <summary>Landing: six pictures orbit the logo once every 14 seconds (OrbitMotion.cs of the real app).</summary>
public partial class LandingView : UserControl
{
    private static readonly (string Asset, double Radius, double Angle, double Size)[] Faces =
    [
        ("landing_circle_1", 180, 5 * Math.PI / 3, 128),
        ("landing_circle_3", 180, .5 * Math.PI / 3, 103),
        ("landing_circle_5", 180, 2 * Math.PI / 3, 112),
        ("landing_circle_2", 120, 0, 71),
        ("landing_circle_6", 180, 4 * Math.PI / 3, 110),
        ("landing_circle_4", 120, Math.PI, 83),
    ];

    private readonly List<TranslateTransform> moves = new();
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private bool running;

    public LandingView()
    {
        AvaloniaXamlLoader.Load(this);
        SizeChanged += (_, _) => Build();
        AttachedToVisualTree += (_, _) =>
        {
            running = true;
            Move();
        };
        DetachedFromVisualTree += (_, _) => running = false;
    }

    private void Build()
    {
        var orbit = this.FindControl<Canvas>("Orbit")!;
        if (orbit.Children.Count > 0 || Bounds.Width <= 0)
            return;
        var width = Bounds.Width;
        var height = orbit.Height;

        // The language card is 20 narrower than the screen; its picture and button 80 narrower than the card.
        var panel = this.FindControl<Border>("LanguagePanel")!;
        panel.CornerRadius = new CornerRadius(28 / Scale.R);
        panel.Padding = new Thickness(
            16 + 24 / Scale.R,
            16 + 16 / Scale.R,
            16 + 24 / Scale.R,
            16 + 24 / Scale.R
        );
        this.FindControl<Image>("LanguagesImage")!.Width = Math.Min(310 * Scale.W, width - 100);
        this.FindControl<Button>("ApplyButton")!.Width = width - 100;

        Place(orbit, Picture("splash.png", 200 * Scale.W, 200 * Scale.H), width, height);
        Place(orbit, Ring(254), width, height);
        Place(orbit, Ring(382), width, height);
        foreach (var face in Faces)
        {
            // The real widget scales the pictures twice (r and then w or h); kept as it is.
            var picture = Picture(
                $"images/{face.Asset}.png",
                face.Size * Scale.R * Scale.W,
                face.Size * Scale.R * Scale.H
            );
            var move = new TranslateTransform();
            picture.RenderTransform = move;
            moves.Add(move);
            Place(orbit, picture, width, height);
        }
    }

    private static Image Picture(string path, double width, double height) =>
        new()
        {
            Source = AppAssets.Load(path),
            Width = width,
            Height = height,
        };

    /// <summary>A circle of ten-pixel dashes and gaps, as many as fit evenly.</summary>
    private static Ellipse Ring(double diameter)
    {
        var (rx, ry) = (diameter * Scale.W / 2, diameter * Scale.H / 2);
        var circumference = Math.PI * (3 * (rx + ry) - Math.Sqrt((3 * rx + ry) * (rx + 3 * ry)));
        var count = Math.Max(8, Math.Round(circumference * Scale.R / 20));
        return new Ellipse
        {
            Width = 2 * rx,
            Height = 2 * ry,
            Stroke = new SolidColorBrush(Color.FromArgb(102, 60, 94, 245)),
            StrokeThickness = 1 / Scale.R,
            // Dash lengths are in units of the stroke thickness, which is one pixel.
            StrokeDashArray = [10, circumference * Scale.R / count - 10],
        };
    }

    private static void Place(Canvas canvas, Control control, double width, double height)
    {
        Canvas.SetLeft(control, (width - control.Width) / 2);
        Canvas.SetTop(control, (height - control.Height) / 2);
        canvas.Children.Add(control);
    }

    private void Move()
    {
        if (!running)
            return;
        var turn = clock.Elapsed.TotalSeconds % 14 / 14 * Math.Tau;
        for (var i = 0; i < moves.Count; i++)
        {
            moves[i].X = Faces[i].Radius * Math.Cos(turn + Faces[i].Angle);
            moves[i].Y = Faces[i].Radius * Math.Sin(turn + Faces[i].Angle);
        }
        TopLevel.GetTopLevel(this)?.RequestAnimationFrame(_ => Move());
    }
}
