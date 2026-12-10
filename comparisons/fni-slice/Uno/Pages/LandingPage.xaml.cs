using FniSlice.Shared;
using FniSlice.Uno.Controls;
using FniSlice.Uno.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;

namespace FniSlice.Uno.Pages;

public sealed partial class LandingPage : Page
{
    // Orbit centre in Canvas coordinates (Canvas is 390 x 400).
    private const double CenterX = 195;
    private const double CenterY = 200;

    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly List<Orbiter> orbiters;
    private int tick;

    public LandingPage()
    {
        InitializeComponent();
        orbiters =
        [
            new(Orb1, 150, 0.0, 0.006),
            new(Orb2, 150, 2.094, 0.006),
            new(Orb3, 150, 4.189, 0.006),
            new(Orb4, 105, 0.5, -0.009),
            new(Orb5, 105, 2.6, -0.009),
            new(Orb6, 105, 4.7, -0.009),
        ];
        timer.Tick += (_, _) =>
        {
            tick++;
            PlaceOrbiters();
        };
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        PlaceOrbiters();
        timer.Start();
        if (App.Preferences.Get("lang_chosen") != "1")
            LangOverlay.Visibility = Visibility.Visible;
        StartupProbe.MarkFirstFrame();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => timer.Stop();

    private void PlaceOrbiters()
    {
        foreach (var orbiter in orbiters)
        {
            var angle = orbiter.Phase + orbiter.Speed * tick;
            var size = orbiter.Shape.Width;
            Canvas.SetLeft(orbiter.Shape, CenterX + orbiter.Radius * Math.Cos(angle) - size / 2);
            Canvas.SetTop(orbiter.Shape, CenterY + orbiter.Radius * Math.Sin(angle) - size / 2);
        }
    }

    private void OnSignIn(object sender, RoutedEventArgs e) => App.RootFrame.Navigate(typeof(LoginPage));

    private void OnRegister(object sender, RoutedEventArgs e) =>
        Toast.Show(Root, "Registration is not part of this demo");

    private void OnLanguageApplied(object? sender, string code)
    {
        App.Preferences.Set("lang", code);
        App.Preferences.Set("lang_chosen", "1");
        App.Lang = code == "sr" ? "sr" : "en";
        LangOverlay.Visibility = Visibility.Collapsed;
    }

    private sealed record Orbiter(Ellipse Shape, double Radius, double Phase, double Speed);
}
