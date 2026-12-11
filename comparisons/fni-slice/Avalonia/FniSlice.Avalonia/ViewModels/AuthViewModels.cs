using System.Text.RegularExpressions;
using FniSlice.Avalonia.Services;
using FniSlice.Shared;

namespace FniSlice.Avalonia.ViewModels;

public sealed class LandingViewModel
{
    public LandingViewModel(ShellViewModel shell)
    {
        Shell = shell;
        SignIn = new Command(() => shell.Push(new LoginViewModel(shell)));
        Register = new Command(() => shell.ShowNotInDemo());
    }

    public ShellViewModel Shell { get; }

    public Command SignIn { get; }

    public Command Register { get; }
}

public sealed partial class LoginViewModel : ObservableObject
{
    private string email = "";
    private string password = "";
    private bool emailError;
    private bool emailFillError;
    private bool showPassword;
    private bool busy;

    public LoginViewModel(ShellViewModel shell)
    {
        Shell = shell;
        SignIn = new Command(() => _ = SignInAsync(), () => CanSubmit);
        Back = new Command(() => shell.Back());
        TogglePassword = new Command(() => ShowPassword = !ShowPassword);
        NotInDemo = new Command(() => shell.ShowNotInDemo());
    }

    public ShellViewModel Shell { get; }

    public Command SignIn { get; }

    public Command Back { get; }

    public Command TogglePassword { get; }

    /// <summary>Forgot password, Google and Apple.</summary>
    public Command NotInDemo { get; }

    public string BackGlyph => AppServices.IsIos ? "" : "";

    public string Email
    {
        get => email;
        set
        {
            if (!SetProperty(ref email, value))
                return;
            EmailError = email.Length > 0 && !EmailPattern().IsMatch(email);
            Changed();
        }
    }

    public string Password
    {
        get => password;
        set
        {
            if (SetProperty(ref password, value))
                Changed();
        }
    }

    /// <summary>The email is not empty and not an address: red border and a hint under the field.</summary>
    public bool EmailError
    {
        get => emailError;
        private set => SetProperty(ref emailError, value);
    }

    /// <summary>Set when Return is pressed on a wrong address: the field turns light red.</summary>
    public bool EmailFillError
    {
        get => emailFillError;
        private set => SetProperty(ref emailFillError, value);
    }

    public bool ShowPassword
    {
        get => showPassword;
        set
        {
            if (SetProperty(ref showPassword, value))
                OnPropertyChanged(nameof(EyeGlyph));
        }
    }

    public string EyeGlyph => showPassword ? "" : "";

    public bool Busy => busy;

    /// <summary>A password and an address: the button turns from dimmed to primary.</summary>
    public bool Valid => password.Length > 0 && EmailPattern().IsMatch(email);

    public bool CanSubmit => Valid && !busy;

    public void SubmitEmail() => EmailFillError = EmailError;

    private void Changed()
    {
        OnPropertyChanged(nameof(Valid));
        OnPropertyChanged(nameof(Busy));
        SignIn.RaiseCanExecuteChanged();
    }

    private async Task SignInAsync()
    {
        busy = true;
        Changed();
        try
        {
            var token = await Shell.Auth.SignInAsync(Email, Password);
            await Shell.Session.SetAsync("token", token);
            Shell.Replace(new HomeViewModel(Shell));
        }
        catch (AuthException)
        {
            Shell.ShowToast(Loc.Instance["requestFailed"]);
        }
        finally
        {
            busy = false;
            Changed();
        }
    }

    [GeneratedRegex("^[^@]+@[^@]+\\.[^@]+")]
    private static partial Regex EmailPattern();
}
