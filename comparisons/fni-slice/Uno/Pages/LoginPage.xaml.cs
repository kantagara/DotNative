using FniSlice.Shared;
using FniSlice.Uno.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace FniSlice.Uno.Pages;

public sealed partial class LoginPage : Page
{
    private bool revealed;

    public LoginPage() => InitializeComponent();

    private string Password => revealed ? PasswordPlain.Text : PasswordBox.Password;

    private void OnBack(object sender, RoutedEventArgs e) => App.RootFrame.GoBack();

    private void OnTextChanged(object sender, TextChangedEventArgs e) => UpdateSubmit();

    private void OnPasswordChanged(object sender, RoutedEventArgs e) => UpdateSubmit();

    private void UpdateSubmit()
    {
        var ready = EmailBox.Text.Trim().Length > 0 && Password.Length > 0;
        SubmitButton.IsEnabled = ready;
        SubmitButton.Background = (Brush)Application.Current.Resources[ready ? "PrimaryBrush" : "DisabledPrimaryBrush"];
    }

    private void OnFieldFocus(object sender, RoutedEventArgs e) => SetFocusBorder(sender, true);

    private void OnFieldBlur(object sender, RoutedEventArgs e) => SetFocusBorder(sender, false);

    private static void SetFocusBorder(object sender, bool focused)
    {
        if (sender is Control control)
            control.BorderBrush = focused
                ? (Brush)Application.Current.Resources["PrimaryBrush"]
                : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }

    private void OnTogglePassword(object sender, RoutedEventArgs e)
    {
        var current = Password;
        revealed = !revealed;
        PasswordBox.Password = current;
        PasswordPlain.Text = current;
        PasswordBox.Visibility = revealed ? Visibility.Collapsed : Visibility.Visible;
        PasswordPlain.Visibility = revealed ? Visibility.Visible : Visibility.Collapsed;
        EyeIcon.Text = revealed ? "" : "";
    }

    private void OnEmailKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter)
            return;
        (revealed ? (Control)PasswordPlain : PasswordBox).Focus(FocusState.Programmatic);
        e.Handled = true;
    }

    private void OnPasswordKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter)
            return;
        e.Handled = true;
        if (SubmitButton.IsEnabled)
            OnSubmit(sender, new RoutedEventArgs());
    }

    private void OnForgot(object sender, RoutedEventArgs e) => Toast.Show(Root, "Not part of this demo");

    private void OnOtherSignIn(object sender, RoutedEventArgs e) => Toast.Show(Root, "Not part of this demo");

    private async void OnSubmit(object sender, RoutedEventArgs e)
    {
        SetBusy(true);
        ErrorText.Visibility = Visibility.Collapsed;
        try
        {
            var token = await App.Auth.SignInAsync(EmailBox.Text.Trim(), Password);
            await App.Secure.SetAsync("token", token);
            App.RootFrame.Navigate(typeof(HomePage));
            App.RootFrame.BackStack.Clear();
        }
        catch (Exception)
        {
            ErrorText.Text = Strings.Get("login_failed", App.Lang);
            ErrorText.Visibility = Visibility.Visible;
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        SubmitButton.IsEnabled = !busy && EmailBox.Text.Trim().Length > 0 && Password.Length > 0;
        Busy.IsActive = busy;
        Busy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }
}
