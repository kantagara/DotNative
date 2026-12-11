using System.Diagnostics;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FniSlice.Avalonia.Services;
using FniSlice.Avalonia.ViewModels;

namespace FniSlice.Avalonia.Views;

/// <summary>Login. The header plays the real app's two-second entrance (LoginMotion.cs).</summary>
public partial class LoginView : UserControl
{
    private static readonly (string Asset, double Size, double Offset)[] Circles =
    [
        ("landing_circle_4", 53, -.4),
        ("landing_circle_2", 53, .4),
        ("landing_circle_1", 106, -.2),
        ("landing_circle_5", 106, .2),
    ];

    private static readonly SplineEasing EaseOut = new(0, 0, .58, 1);
    private readonly List<(ScaleTransform Scale, TranslateTransform Slide, double Offset)> circles =
        new();
    private readonly Image logo;
    private readonly Stopwatch clock = new();

    public LoginView()
    {
        AvaloniaXamlLoader.Load(this);
        var header = this.FindControl<Panel>("Header")!;
        foreach (var (asset, size, offset) in Circles)
        {
            var (scale, slide) = (new ScaleTransform(), new TranslateTransform());
            header.Children.Add(
                new Image
                {
                    Source = AppAssets.Load($"images/{asset}.png"),
                    Width = size * Scale.W,
                    Height = size * Scale.H,
                    RenderTransform = new TransformGroup { Children = { scale, slide } },
                }
            );
            circles.Add((scale, slide, offset));
        }
        logo = new Image
        {
            Source = AppAssets.Load("images/logo.png"),
            Width = 122 * Scale.W,
            RenderTransform = new ScaleTransform(),
        };
        header.Children.Add(logo);

        // Return in the email field marks a wrong address, as in the real form.
        this.FindControl<TextBox>("EmailBox")!.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
                (DataContext as LoginViewModel)?.SubmitEmail();
        };
        AttachedToVisualTree += (_, _) =>
        {
            clock.Restart();
            Animate();
        };
    }

    /// <summary>With the keyboard up the form scrolls to its end: the fields and Sign in all stay in view.</summary>
    public void ShowSignIn() =>
        Dispatcher.UIThread.Post(
            () => this.FindControl<ScrollViewer>("FormScroll")!.ScrollToEnd(),
            DispatcherPriority.Background
        );

    /// <summary>0 to 0.3: the logo fades and grows in; 0.3 to 0.4: the circles grow; 0.4 to 0.6: they slide apart.</summary>
    private void Animate()
    {
        var progress = Math.Min(1, clock.Elapsed.TotalSeconds / 2);
        var grow = EaseOut.Ease(Interval(progress, .3, .4));
        var slide = EaseOut.Ease(Interval(progress, .4, .6));
        var width = this.FindControl<Panel>("Header")!.Bounds.Width;
        foreach (var circle in circles)
        {
            circle.Scale.ScaleX = circle.Scale.ScaleY = grow;
            circle.Slide.X = width * circle.Offset * slide * grow;
        }
        var appear = Interval(progress, 0, .3);
        logo.Opacity = appear;
        var scale = (ScaleTransform)logo.RenderTransform!;
        scale.ScaleX = scale.ScaleY = .5 + .5 * EaseOut.Ease(appear);
        if (progress < 1 && this.IsAttachedToVisualTree())
            TopLevel.GetTopLevel(this)?.RequestAnimationFrame(_ => Animate());
    }

    private static double Interval(double value, double start, double end) =>
        Math.Clamp((value - start) / (end - start), 0, 1);
}
