using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using FniSlice.Avalonia.ViewModels;

namespace FniSlice.Avalonia.Views;

public partial class LoginView : UserControl
{
    private IInputPane? inputPane;

    public LoginView()
    {
        AvaloniaXamlLoader.Load(this);
        // Focusable so that tapping outside the fields can move focus here and hide the keyboard.
        Focusable = true;
        DataContextChanged += (_, _) =>
        {
            if (DataContext is LoginViewModel vm)
            {
                vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(LoginViewModel.ShowPassword))
                        UpdateMask(vm);
                };
                UpdateMask(vm);
            }
        };

        // Return in the email field moves to the password field.
        this.FindControl<TextBox>("EmailBox")!.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter)
                return;
            this.FindControl<TextBox>("PasswordBox")?.Focus();
            e.Handled = true;
        };

        // Return in the password field runs Sign in.
        this.FindControl<TextBox>("PasswordBox")!.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || DataContext is not LoginViewModel vm)
                return;
            if (vm.SignInCommand.CanExecute(null))
                vm.SignInCommand.Execute(null);
            e.Handled = true;
        };

        // A tap that is not on a text field clears focus, which hides the keyboard.
        PointerPressed += (_, e) =>
        {
            if (e.Source is not TextBox)
                Focus();
        };

        AttachedToVisualTree += (_, _) =>
        {
            // Keep the Sign in button above the software keyboard: bottom padding = keyboard height.
            inputPane = TopLevel.GetTopLevel(this)?.PlatformImpl?.TryGetFeature<IInputPane>();
            if (inputPane is not null)
                inputPane.StateChanged += (_, _) => UpdateKeyboardPadding();
        };
    }

    private void UpdateKeyboardPadding()
    {
        var height = inputPane?.OccludedRect.Height ?? 0;
        if (this.FindControl<ScrollViewer>("LoginScroll") is { } scroll)
            scroll.Padding = new Thickness(0, 0, 0, height);
    }

    /// <summary>Bullets while hidden, plain text when the eye is toggled.</summary>
    private void UpdateMask(LoginViewModel vm)
    {
        if (this.FindControl<TextBox>("PasswordBox") is { } box)
            box.PasswordChar = vm.ShowPassword ? '\0' : '•';
    }
}
