using System.Text.RegularExpressions;
using FniSlice.Maui.Services;
using FniSlice.Shared;
using Microsoft.Maui.Controls.Shapes;

namespace FniSlice.Maui.Views;

/// <summary>Sign-in form (LoginScreen.cs, LoginMotion.cs). Success stores the session token and opens Home.</summary>
public sealed class LoginPage : ContentPage
{
    private readonly AppState _state;
    private readonly Entry _email;
    private readonly Entry _password;
    private readonly Border _emailBox;
    private readonly Label _emailError;
    private readonly Label _eye;
    private readonly Border _submit;
    private readonly Image _arrow;
    private readonly Microsoft.Maui.Controls.Shapes.Path _busy;
    private readonly List<(View View, double Offset)> _circles = new();
    private readonly View _logo;
    private readonly double _width = Ui.Width - 32 * Ui.W;
    private bool _signingIn;
    private bool _played;

    public LoginPage(AppState state)
    {
        _state = state;
        var (w, h, r) = (Ui.W, Ui.H, Ui.R);
        var sp = w;

        // Header: four faces slide out from behind the logo (LoginMotion.Header).
        var header = new Grid { HeightRequest = 122 * h, WidthRequest = _width };
        void Circle(string asset, double size, double offset)
        {
            var image = Ui.Img($"images/{asset}.png", size * w, size * h);
            _circles.Add((image, offset));
            header.Add(image);
        }
        Circle("landing_circle_4", 53, -.4);
        Circle("landing_circle_2", 53, .4);
        Circle("landing_circle_1", 106, -.2);
        Circle("landing_circle_5", 106, .2);
        header.Add(_logo = Ui.Img("images/logo.png", 122 * w, 122 * h));
        Animate(0);

        _email = Field(_state.T("email"), sp);
        _email.Keyboard = Keyboard.Email;
        _email.IsTextPredictionEnabled = false;
        _email.ReturnType = ReturnType.Next;
        _emailBox = FieldBox(_email, new Thickness(16 * w, 0), Theme.Surface);
        _emailError = Ui.Text(_state.T("emailError"), 12 * sp, color: Theme.Warning);
        _emailError.Margin = new Thickness(12 * w, 8);
        _emailError.IsVisible = false;

        _password = Field(_state.T("password"), sp);
        _password.IsPassword = true;
        _password.ReturnType = ReturnType.Done;
        _eye = Ui.Glyph("", 24 * sp, 48 * w, 56 * h);
        _eye.HorizontalOptions = LayoutOptions.End;
        Ui.OnTap(
            _eye,
            () =>
            {
                _password.IsPassword = !_password.IsPassword;
                _eye.Text = _password.IsPassword ? "" : "";
            }
        );
        var passwordBox = FieldBox(
            _password,
            new Thickness(16 * w, 0, 56 * w, 0),
            Color.FromRgb(246, 246, 246)
        );
        var passwordRow = new Grid
        {
            Margin = new Thickness(0, 32 * h, 0, 0),
            Children = { passwordBox, _eye },
        };

        var forgot = Ui.Text(
            _state.T("forgotPassword"),
            16 * sp,
            color: Theme.Primary,
            align: TextAlignment.Center
        );
        forgot.HeightRequest = 48;
        forgot.Margin = new Thickness(0, 16 * h);
        Ui.OnTap(forgot, () => Ui.NotInDemo(_state));

        _arrow = Ui.Img("icons/arrow_right.png", 24 * w, 24 * h, tint: Colors.White);
        _busy = new Microsoft.Maui.Controls.Shapes.Path
        {
            // A ring with its top quarter open (FniChrome.Busy).
            Data = (Geometry)
                new PathGeometryConverter().ConvertFromInvariantString(
                    "M 19.6 4.4 A 10.75 10.75 0 1 1 4.4 4.4"
                )!,
            Stroke = Colors.White,
            StrokeThickness = 2.5,
            WidthRequest = 24,
            HeightRequest = 24,
            Scale = w,
            IsVisible = false,
        };
        _submit = Ui.Box(
            Ui.Row(
                20 * w,
                Ui.Text(_state.T("signIn"), 14 * sp, "Medium", Colors.White),
                _arrow,
                _busy
            ),
            radius: 16 * r
        );
        _submit.HeightRequest = 56 * h;
        Ui.OnTap(_submit, () => _ = SignInAsync());

        var or = Ui.Text(_state.T("orSignUpWith"), 16 * sp, "Medium", align: TextAlignment.Center);
        or.Margin = new Thickness(0, 16 * h);

        View Social(string asset, bool apple)
        {
            var button = Ui.Box(
                Ui.Img(
                    $"icons/{asset}.png",
                    24 * w,
                    (apple ? 20 : 24) * h,
                    tint: apple ? Theme.Ink : null
                ),
                Theme.Surface,
                16 * r
            );
            button.WidthRequest = 56 * w;
            button.HeightRequest = 56 * h;
            button.Margin = 4;
            return Ui.OnTap(button, () => Ui.NotInDemo(_state));
        }

        var title = Ui.Text(_state.T("signIn"), 32 * sp, "Bold", align: TextAlignment.Center);
        title.Margin = new Thickness(0, 24 * h, 0, 8 * h);
        var body = Ui.Text(
            _state.T("loginBody"),
            14 * sp,
            color: Color.FromRgb(128, 128, 128),
            align: TextAlignment.Center
        );
        body.Margin = new Thickness(0, 0, 0, 24 * h);

        var form = new VerticalStackLayout
        {
            Padding = new Thickness(16 * w, 0),
            Children =
            {
                header,
                title,
                body,
                _emailBox,
                _emailError,
                passwordRow,
                forgot,
                _submit,
                or,
                Ui.Row(16 * w, Social("google", false), Social("apple", true)),
            },
        };

        var back = Ui.Glyph(DeviceInfo.Platform == DevicePlatform.iOS ? "" : "", 24, 56, 56);
        back.HorizontalOptions = LayoutOptions.Start;
        Ui.OnTap(back, Ui.Pop);

        var page = new Grid { RowDefinitions = { new(56), new(GridLength.Star) } };
        page.Add(back);
        var scroll = new ScrollView { Content = form };
        page.Add(scroll, 0, 1);
        // With the keyboard up the form scrolls to its end: the fields and the Sign in button stay in view.
        void Reveal()
        {
            // The page shrinks above the keyboard while it opens: scroll again once it has settled.
            foreach (var delay in new[] { 350, 800 })
                Dispatcher.DispatchDelayed(
                    TimeSpan.FromMilliseconds(delay),
                    () => _ = scroll.ScrollToAsync(0, scroll.ContentSize.Height, true)
                );
        }
        // The keyboard can come up after the field already has focus: the scroll view shrinks then.
        scroll.SizeChanged += (_, _) =>
        {
            if (_email.IsFocused || _password.IsFocused)
                Reveal();
        };
        _email.Focused += (_, _) => Reveal();
        _password.Focused += (_, _) => Reveal();
        Ui.Root(this, Theme.Background, page);

        _email.TextChanged += (_, _) => Validate();
        _password.TextChanged += (_, _) => Validate();
        _email.Completed += (_, _) =>
        {
            // ValidateLoginEmailFill: a submitted invalid email also turns the field red.
            _emailBox.BackgroundColor = EmailInvalid ? Color.FromRgb(255, 226, 226) : Theme.Surface;
            _password.Focus();
        };
        _password.Completed += (_, _) => _ = SignInAsync();
        Validate();
    }

    private bool EmailValid => Regex.IsMatch(_email.Text ?? "", "^[^@]+@[^@]+\\.[^@]+");

    private bool EmailInvalid => _email.Text?.Length > 0 && !EmailValid;

    private bool CanSignIn => _password.Text?.Length > 0 && _email.Text?.Length > 0;

    private static Entry Field(string placeholder, double sp) =>
        new()
        {
            Placeholder = placeholder,
            PlaceholderColor = Theme.Hint,
            FontFamily = "Regular",
            FontSize = 16 * sp,
            TextColor = Theme.Ink,
            BackgroundColor = Colors.Transparent,
            VerticalOptions = LayoutOptions.Center,
        };

    /// <summary>The rounded field: surface fill, 1 px border that turns primary while the entry has focus.</summary>
    private static Border FieldBox(Entry entry, Thickness padding, Color stroke)
    {
        var box = new Border
        {
            Content = entry,
            Padding = padding,
            HeightRequest = 56 * Ui.H,
            BackgroundColor = Theme.Surface,
            Stroke = stroke,
            StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 16 * Ui.R },
        };
        entry.Focused += (_, _) => box.Stroke = Theme.Primary;
        entry.Unfocused += (_, _) => box.Stroke = stroke;
        return box;
    }

    private void Validate()
    {
        _emailError.IsVisible = EmailInvalid;
        if (!_email.IsFocused)
            _emailBox.Stroke = EmailInvalid ? Theme.Warning : Theme.Surface;
        _submit.BackgroundColor = CanSignIn ? Theme.Primary : Theme.Primary.WithAlpha(51 / 255f);
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        StartupProbe.MarkFirstFrame();
        if (_played)
            return;
        _played = true;
        // LoginPlayer: the header animation runs once, for two seconds.
        new Animation(Animate).Commit(this, "header", 16, 2000, Easing.Linear);
    }

    private void Animate(double progress)
    {
        var outer = EaseOut(Interval(progress, .3, .4));
        var slide = EaseOut(Interval(progress, .4, .6));
        foreach (var (view, offset) in _circles)
        {
            view.Scale = outer;
            view.TranslationX = _width * offset * slide * outer;
        }
        var logo = Interval(progress, 0, .3);
        _logo.Opacity = logo;
        _logo.Scale = .5 + .5 * EaseOut(logo);
    }

    private static double Interval(double value, double start, double end) =>
        Math.Clamp((value - start) / (end - start), 0, 1);

    // Cubic Bezier (0, 0, .58, 1), evaluated by its x coordinate.
    private static double EaseOut(double x)
    {
        double lo = 0,
            hi = 1;
        for (var i = 0; i < 20; i++)
        {
            var t = (lo + hi) / 2;
            if (3 * (1 - t) * t * t * .58 + t * t * t < x)
                lo = t;
            else
                hi = t;
        }
        var u = (lo + hi) / 2;
        return 3 * (1 - u) * u * u + u * u * u;
    }

    private async Task SignInAsync()
    {
        if (!CanSignIn || _signingIn)
            return;
        _signingIn = true;
        _arrow.IsVisible = false;
        _busy.IsVisible = true;
        _ = _busy.RotateToAsync(3600, 10000);
        try
        {
            var token = await _state.Auth.SignInAsync(_email.Text ?? "", _password.Text ?? "");
            await _state.Session.SetAsync(AppState.TokenKey, token);
            ((App)Application.Current!).ReplaceRoot(new HomePage(_state));
        }
        catch (AuthException)
        {
            Ui.Toast(_state.T("requestFailed"));
        }
        _busy.CancelAnimations();
        _busy.Rotation = 0;
        _busy.IsVisible = false;
        _arrow.IsVisible = true;
        _signingIn = false;
    }
}
