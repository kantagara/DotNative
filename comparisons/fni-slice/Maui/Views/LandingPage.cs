using FniSlice.Maui.Services;
using FniSlice.Shared;
using Microsoft.Maui.Controls.Shapes;

namespace FniSlice.Maui.Views;

/// <summary>
/// Landing (LandingScreen.cs): the orbit (OrbitMotion.cs), title, sign-in button and the register line.
/// Shows the language card until a language is stored.
/// </summary>
public sealed class LandingPage : ContentPage
{
    // Asset, orbit radius, start angle and size, as in OrbitMotion.Faces.
    private static readonly (string Asset, double Radius, double Angle, double Size)[] Faces =
    {
        ("landing_circle_1", 180, 5 * Math.PI / 3, 128),
        ("landing_circle_3", 180, .5 * Math.PI / 3, 103),
        ("landing_circle_5", 180, 2 * Math.PI / 3, 112),
        ("landing_circle_2", 120, 0, 71),
        ("landing_circle_6", 180, 4 * Math.PI / 3, 110),
        ("landing_circle_4", 120, Math.PI, 83),
    };

    private readonly AppState _state;
    private readonly AbsoluteLayout _orbit = new();
    private readonly List<Image> _faces = new();
    private bool _languages;

    public LandingPage(AppState state)
    {
        _state = state;
        _languages = !state.LanguageChosen;
        BuildOrbit();
        Build();
    }

    private void Build()
    {
        var (w, h, sp) = (Ui.W, Ui.H, Ui.R);
        (_orbit.Parent as Layout)?.Remove(_orbit);

        var signIn = Ui.Box(
            Ui.Row(
                20 * w,
                Ui.Text(_state.T("signIn"), 16 * sp, "ExtraBold", Colors.White),
                Ui.Img("icons/arrow_right.png", 24 * w, 24 * h, tint: Colors.White)
            ),
            Theme.Primary,
            16 * sp
        );
        signIn.HeightRequest = 56 * h;
        signIn.Margin = new Thickness(0, 32 * h, 0, 24 * h);
        Ui.OnTap(signIn, () => _ = Navigation.PushAsync(new LoginPage(_state)));

        var register = Ui.Row(
            0,
            Ui.Text(_state.T("dontHaveProfile") + " ", 16 * sp, color: Theme.Muted),
            Ui.OnTap(
                Ui.Text(_state.T("register"), 16 * sp, "ExtraBold", Theme.Primary),
                () => Ui.NotInDemo(_state)
            )
        );

        var body = Ui.Text(
            _state.T("landingBody"),
            14 * sp,
            color: Theme.Muted,
            align: TextAlignment.Center
        );
        body.Margin = new Thickness(0, 8 * h, 0, 0);
        var copy = new VerticalStackLayout
        {
            Padding = new Thickness(16 * w, 24 * h),
            Children =
            {
                Ui.Text(_state.T("landingTitle"), 32 * sp, "Bold", align: TextAlignment.Center),
                body,
                signIn,
                register,
            },
        };

        var root = Ui.Root(
            this,
            Theme.Background,
            new ScrollView { Content = new VerticalStackLayout { Children = { _orbit, copy } } }
        );
        if (_languages)
            root.Add(LanguageCard());
    }

    /// <summary>The language card: a flag switches and stores the language at once, Apply closes the card.</summary>
    private View LanguageCard()
    {
        var (w, h, r) = (Ui.W, Ui.H, Ui.R);
        var panelWidth = Ui.Width - 20 * r;
        var textWidth = panelWidth - 80 * r;

        View Language(string name, string code, string flag)
        {
            var selected = _state.Lang == code;
            var ring = Ui.Box(
                Ui.Img($"flags/{flag}.png", 46 * r, 46 * r, Aspect.AspectFill, 23 * r),
                selected ? Theme.Primary.WithAlpha(38 / 255f) : Theme.Surface,
                25 * r
            );
            ring.WidthRequest = ring.HeightRequest = 50 * r;
            var column = new VerticalStackLayout
            {
                Spacing = 8 * h,
                Children = { ring, Ui.Text(name, 14 * r, align: TextAlignment.Center) },
            };
            return Ui.OnTap(
                column,
                () =>
                {
                    _state.SetLanguage(code);
                    Build();
                }
            );
        }

        var apply = Ui.Box(
            Ui.Text(_state.T("apply"), 16 * r, color: Colors.White, align: TextAlignment.Center),
            Theme.Primary,
            16 * r
        );
        apply.WidthRequest = textWidth;
        apply.HeightRequest = 56 * h;
        apply.Margin = new Thickness(0, 32 * h, 0, 0);
        Ui.OnTap(
            apply,
            () =>
            {
                _languages = false;
                Build();
            }
        );

        var flags = new HorizontalStackLayout
        {
            Spacing = 32 * w,
            HorizontalOptions = LayoutOptions.Center,
            Margin = new Thickness(0, 32 * h, 0, 0),
            Children =
            {
                Language("Srpski", "sr", "serbia"),
                Language("English", "en", "uk"),
                Language("Русский", "ru", "ru"),
            },
        };

        var title = Ui.Text(_state.T("chooseLanguage"), 24 * r, align: TextAlignment.Center);
        title.Margin = new Thickness(0, 16 * h, 0, 0);
        var panel = new VerticalStackLayout
        {
            Children =
            {
                Ui.Img("images/languages.png", Math.Min(310 * w, textWidth), 310 * h),
                title,
            },
        };
        if (_state.T("languageBody").Length > 0)
            panel.Add(Ui.Text(_state.T("languageBody"), 14 * r, align: TextAlignment.Center));
        panel.Add(flags);
        panel.Add(apply);

        var card = Ui.Box(
            panel,
            Theme.Surface,
            28,
            new Thickness(24 + 16 * r, 16 + 16 * r, 24 + 16 * r, 24 + 16 * r)
        );
        card.WidthRequest = panelWidth;
        card.VerticalOptions = LayoutOptions.Center;
        return new Grid
        {
            BackgroundColor = Color.FromRgba(0, 0, 0, 138),
            SafeAreaEdges = SafeAreaEdges.None,
            Padding = new Thickness(0, 78),
            Children =
            {
                new ScrollView { Content = card, VerticalOptions = LayoutOptions.Center },
            },
        };
    }

    private void BuildOrbit()
    {
        var (w, h, r) = (Ui.W, Ui.H, Ui.R);
        var (width, height) = (Ui.Width, 426 * h);
        _orbit.WidthRequest = width;
        _orbit.HeightRequest = height;

        void Place(View view, double viewWidth, double viewHeight) =>
            Ui.Place(
                _orbit,
                view,
                new Rect((width - viewWidth) / 2, (height - viewHeight) / 2, viewWidth, viewHeight)
            );

        Place(Ui.Img("splash.png", 200 * w, 200 * h), 200 * w, 200 * h);
        foreach (var diameter in new[] { 254.0, 382.0 })
            Place(
                new Ellipse
                {
                    Stroke = Theme.Primary.WithAlpha(102 / 255f),
                    StrokeThickness = 1,
                    StrokeDashArray = new DoubleCollection { 10, 10 },
                },
                diameter * w,
                diameter * h
            );
        foreach (var face in Faces)
        {
            var image = Ui.Img($"images/{face.Asset}.png", face.Size * r * w, face.Size * r * h);
            _faces.Add(image);
            Place(image, face.Size * r * w, face.Size * r * h);
        }
        Turn(0);
    }

    /// <summary>Moves the six faces to their place for one orbit position (0..1). Only translations change.</summary>
    private void Turn(double progress)
    {
        for (var i = 0; i < Faces.Length; i++)
        {
            var angle = progress * Math.Tau + Faces[i].Angle;
            _faces[i].TranslationX = Faces[i].Radius * Ui.R * Math.Cos(angle);
            _faces[i].TranslationY = Faces[i].Radius * Ui.R * Math.Sin(angle);
        }
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        StartupProbe.MarkFirstFrame();
        // One turn takes 14 seconds, as in OrbitPlayer.
        new Animation(Turn).Commit(this, "orbit", 16, 14000, Easing.Linear, repeat: () => true);
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        this.AbortAnimation("orbit");
    }
}
