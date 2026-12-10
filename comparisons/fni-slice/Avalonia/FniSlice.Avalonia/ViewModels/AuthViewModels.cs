using FniSlice.Shared;

namespace FniSlice.Avalonia.ViewModels;

public sealed class LandingViewModel
{
    public LandingViewModel(ShellViewModel shell)
    {
        SignIn = new Command(() => shell.Push(new LoginViewModel(shell)));
        Register = new Command(() => shell.ShowToast("Registration is not part of this demo"));
    }

    public Command SignIn { get; }

    public Command Register { get; }
}

public sealed class LoginViewModel : ObservableObject
{
    private readonly ShellViewModel shell;
    private string email = "";
    private string password = "";
    private string error = "";
    private bool showPassword;
    private bool busy;

    public LoginViewModel(ShellViewModel shell)
    {
        this.shell = shell;
        SignInCommand = new Command(() => _ = SignInAsync(), () => CanSubmit);
        Back = new Command(() => shell.Back());
        TogglePassword = new Command(() => ShowPassword = !ShowPassword);
        ForgotPassword = new Command(() => shell.ShowToast("Not part of this demo"));
        SocialSignIn = new Command(() => shell.ShowToast("Not part of this demo"));
    }

    public Command SignInCommand { get; }

    public Command Back { get; }

    public Command TogglePassword { get; }

    public Command ForgotPassword { get; }

    public Command SocialSignIn { get; }

    public string Email
    {
        get => email;
        set => Changed(SetProperty(ref email, value));
    }

    public string Password
    {
        get => password;
        set => Changed(SetProperty(ref password, value));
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

    /// <summary>Material "visibility" while the password is hidden, "visibility_off" while shown.</summary>
    public string EyeGlyph => showPassword ? "\ue6be" : "\ue6bd";

    public string Error
    {
        get => error;
        private set
        {
            if (SetProperty(ref error, value))
                OnPropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => error.Length > 0;

    public bool CanSubmit => !busy && email.Trim().Length > 0 && password.Length > 0;

    private void Changed(bool changed)
    {
        if (!changed)
            return;
        OnPropertyChanged(nameof(CanSubmit));
        SignInCommand.RaiseCanExecuteChanged();
    }

    private async Task SignInAsync()
    {
        busy = true;
        Changed(true);
        Error = "";
        try
        {
            var token = await shell.Auth.SignInAsync(Email, Password);
            await shell.Platform.SecureStore.SetAsync("token", token);
            shell.Replace(new HomeViewModel(shell));
        }
        catch (AuthException e)
        {
            Error = e.Message;
        }
        finally
        {
            busy = false;
            Changed(true);
        }
    }
}
