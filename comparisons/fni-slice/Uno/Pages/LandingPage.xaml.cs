using System.Diagnostics;
using FniSlice.Shared;
using FniSlice.Uno.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FniSlice.Uno.Pages;

public sealed partial class LandingPage : Page
{
    // OrbitMotion.Faces: asset, orbit radius, start angle, size. One turn takes 14 seconds.
    private static readonly (string Asset, double Radius, double Angle, double Size)[] Faces =
    [
        ("landing_circle_1", 180, 5 * Math.PI / 3, 128),
        ("landing_circle_3", 180, .5 * Math.PI / 3, 103),
        ("landing_circle_5", 180, 2 * Math.PI / 3, 112),
        ("landing_circle_2", 120, 0, 71),
        ("landing_circle_6", 180, 4 * Math.PI / 3, 110),
        ("landing_circle_4", 120, Math.PI, 83),
    ];

    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly TranslateTransform[] moves = new TranslateTransform[Faces.Length];

    public LandingPage()
    {
        InitializeComponent();
        Orbit.Clip = new RectangleGeometry
        {
            Rect = new Windows.Foundation.Rect(0, 0, 375, 426 * App.VScale),
        };
        for (var i = 0; i < Faces.Length; i++)
        {
            // The real screen scales the face size twice (by r and by w or h).
            var size = Faces[i].Size * App.Scale;
            Orbit.Children.Add(
                new Image
                {
                    Source = L.Image($"images/{Faces[i].Asset}.png"),
                    Width = size,
                    Height = size * App.VScale,
                    Stretch = Stretch.Uniform,
                    RenderTransform = moves[i] = new TranslateTransform(),
                }
            );
        }
        SignInArrow.Source = L.WhiteTint("icons/arrow_right.png");
        ApplyTexts();
        ApplyInsets();
        PlaceFaces(null, null!);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        App.LanguageChanged += ApplyTexts;
        App.InsetsChanged += ApplyInsets;
        CompositionTarget.Rendering += PlaceFaces;
        if (App.Preferences.Get("selected_local") is null)
            LangOverlay.Visibility = Visibility.Visible;
        StartupProbe.MarkFirstFrame();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        App.LanguageChanged -= ApplyTexts;
        App.InsetsChanged -= ApplyInsets;
        CompositionTarget.Rendering -= PlaceFaces;
    }

    private void ApplyTexts()
    {
        TitleText.Text = L.Get("landingTitle");
        BodyText.Text = L.Get("landingBody");
        SignInText.Text = L.Get("signIn");
        NoProfileText.Text = L.Get("dontHaveProfile");
        RegisterText.Text = L.Get("register");
        LangCard.Refresh();
    }

    private void ApplyInsets() =>
        Safe.Padding = new Thickness(0, App.Top, 0, Math.Max(App.Bottom, App.Keyboard));

    private void PlaceFaces(object? sender, object e)
    {
        var turn = clock.Elapsed.TotalSeconds % 14 / 14 * Math.Tau;
        for (var i = 0; i < Faces.Length; i++)
        {
            moves[i].X = Faces[i].Radius * Math.Cos(turn + Faces[i].Angle);
            moves[i].Y = Faces[i].Radius * Math.Sin(turn + Faces[i].Angle);
        }
    }

    private void OnSignIn(object sender, RoutedEventArgs e) =>
        App.RootFrame.Navigate(typeof(LoginPage));

    private void OnRegister(object sender, RoutedEventArgs e) => App.NotInDemo();

    private void OnLanguageApplied(object? sender, EventArgs e) =>
        LangOverlay.Visibility = Visibility.Collapsed;
}
