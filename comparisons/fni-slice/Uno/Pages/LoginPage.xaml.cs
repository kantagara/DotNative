using System.Diagnostics;
using System.Text.RegularExpressions;
using FniSlice.Shared;
using FniSlice.Uno.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace FniSlice.Uno.Pages;

public sealed partial class LoginPage : Page
{
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly (Image Image, double Offset)[] circles;
    private bool busy;

    public LoginPage()
    {
        InitializeComponent();
        circles = [(Circle4, -.4), (Circle2, .4), (Circle1, -.2), (Circle5, .2)];
        foreach (var (image, _) in circles)
            image.RenderTransform = new CompositeTransform();
        Logo.RenderTransform = new CompositeTransform();
        BackIcon.Text = OperatingSystem.IsIOS() ? "" : "";
        EmailBox.BorderThickness = PasswordBox.BorderThickness = new Thickness(App.Px(1));
        EmailError.Margin = new Thickness(12, App.Px(8), 12, App.Px(8));
        GoogleBox.Padding = AppleBox.Padding = new Thickness(App.Px(4));
        SubmitArrow.Source = L.WhiteTint("icons/arrow_right.png");
        AppleIcon.Source = L.InkTint("icons/apple.png");
        TitleText.Text = L.Get("signIn");
        BodyText.Text = L.Get("loginBody");
        EmailBox.PlaceholderText = L.Get("email");
        PasswordBox.PlaceholderText = L.Get("password");
        ForgotText.Text = L.Get("forgotPassword");
        SubmitText.Text = L.Get("signIn");
        OrText.Text = L.Get("orSignUpWith");
        EmailError.Text = L.Get("emailError");
        ApplyInsets();
        Animate(null, null!);
    }

    private bool EmailValid => Regex.IsMatch(EmailBox.Text, "^[^@]+@[^@]+\\.[^@]+");

    private bool CanSignIn => PasswordBox.Password.Length > 0 && EmailValid;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        App.InsetsChanged += ApplyInsets;
        CompositionTarget.Rendering += Animate;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        App.InsetsChanged -= ApplyInsets;
        CompositionTarget.Rendering -= Animate;
    }

    private void ApplyInsets()
    {
        Safe.Padding = new Thickness(0, App.Top, 0, Math.Max(App.Bottom, App.Keyboard));
        // With the keyboard up, scroll the form so the fields and the Sign in button all stay in view.
        if (App.Keyboard > 0)
            DispatcherQueue.TryEnqueue(() =>
            {
                Scroll.UpdateLayout();
                var offset = SubmitButton
                    .TransformToVisual(Scroll)
                    .TransformPoint(new Windows.Foundation.Point(0, SubmitButton.ActualHeight + 16))
                    .Y;
                var overflow = offset - Scroll.ViewportHeight;
                if (overflow > 0)
                    Scroll.ChangeView(null, Scroll.VerticalOffset + overflow, null, true);
            });
    }

    // LoginMotion.Header over LoginPlayer's two seconds; afterwards only the spinner turns.
    private void Animate(object? sender, object e)
    {
        var seconds = clock.Elapsed.TotalSeconds;
        BusyTurn.Angle = seconds * 360 % 360;
        if (seconds > 2.1 && sender is not null)
            return;
        var progress = Math.Min(1, seconds / 2);
        var outer = EaseOut(Interval(progress, .3, .4));
        var slide = EaseOut(Interval(progress, .4, .6));
        foreach (var (image, offset) in circles)
        {
            var move = (CompositeTransform)image.RenderTransform;
            move.TranslateX = 343 * offset * slide * outer;
            move.ScaleX = move.ScaleY = outer;
        }
        var logo = Interval(progress, 0, .3);
        Logo.Opacity = logo;
        var scale = (CompositeTransform)Logo.RenderTransform;
        scale.ScaleX = scale.ScaleY = .5 + .5 * EaseOut(logo);
    }

    private static double Interval(double value, double start, double end) =>
        Math.Clamp((value - start) / (end - start), 0, 1);

    // The real easeOut: cubic Bezier (0, 0, .58, 1), evaluated by its x coordinate.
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

    private void Update()
    {
        var emailError = EmailBox.Text.Length > 0 && !EmailValid;
        EmailError.Visibility = emailError ? Visibility.Visible : Visibility.Collapsed;
        EmailBox.BorderBrush = Brush(
            emailError ? "ErrorBrush"
            : EmailBox.FocusState != FocusState.Unfocused ? "PrimaryBrush"
            : "SurfaceBrush"
        );
        PasswordBox.BorderBrush =
            PasswordBox.FocusState != FocusState.Unfocused
                ? Brush("PrimaryBrush")
                : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 246, 246, 246));
        SubmitButton.IsEnabled = CanSignIn && !busy;
        SubmitButton.Background = Brush(CanSignIn ? "PrimaryBrush" : "DisabledPrimaryBrush");
        SubmitArrow.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
        Busy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    private static Brush Brush(string key) => App.Brush(key);

    private void OnFocusChanged(object sender, RoutedEventArgs e) => Update();

    private void OnEmailChanged(object sender, TextChangedEventArgs e)
    {
        Update();
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        Update();
    }

    private void OnEmailKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
            PasswordBox.Focus(FocusState.Programmatic);
    }

    private void OnPasswordKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
            OnSubmit(sender, e);
    }

    private void OnTogglePassword(object sender, RoutedEventArgs e)
    {
        var shown = PasswordBox.PasswordRevealMode != PasswordRevealMode.Visible;
        PasswordBox.PasswordRevealMode = shown
            ? PasswordRevealMode.Visible
            : PasswordRevealMode.Hidden;
        EyeIcon.Text = shown ? "" : "";
    }

    private async void OnSubmit(object sender, RoutedEventArgs e)
    {
        if (!CanSignIn || busy)
            return;
        busy = true;
        Update();
        try
        {
            await App.SignInAsync(EmailBox.Text.Trim(), PasswordBox.Password);
        }
        catch (AuthException)
        {
            App.Toast(L.Get("requestFailed"));
        }
        finally
        {
            busy = false;
            Update();
        }
    }

    private void OnBack(object sender, RoutedEventArgs e) => App.RootFrame.GoBack();

    private void OnForgot(object sender, RoutedEventArgs e) => App.NotInDemo();

    private void OnSocial(object sender, RoutedEventArgs e) => App.NotInDemo();
}
