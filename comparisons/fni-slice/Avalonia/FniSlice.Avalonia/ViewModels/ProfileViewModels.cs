using FniSlice.Avalonia.Services;
using FniSlice.Shared;

namespace FniSlice.Avalonia.ViewModels;

public sealed class ProfileTabViewModel : ObservableObject
{
    private bool showLanguages;

    public ProfileTabViewModel(ShellViewModel shell)
    {
        Shell = shell;
        NotInDemo = new Command(() => shell.ShowNotInDemo());
        ToggleDark = new Command(() =>
        {
            shell.DarkMode = !shell.DarkMode;
            OnPropertyChanged(nameof(DarkMode));
        });
        ToggleLanguages = new Command(() => ShowLanguages = !ShowLanguages);
        SignOut = new Command(() =>
        {
            shell.Session.Remove("token");
            (shell.Current as HomeViewModel)?.Detach();
            shell.Replace(new LandingViewModel(shell));
        });
    }

    public ShellViewModel Shell { get; }

    /// <summary>The edit badge, Add or change a sport, Edit your information, Terms, Privacy policy, Ad privacy settings.</summary>
    public Command NotInDemo { get; }

    public Command ToggleDark { get; }

    public Command ToggleLanguages { get; }

    public Command SignOut { get; }

    public string Greeting => $"{Loc.Instance["hello"]}, {SliceData.FirstName}";

    public string Nickname => SliceData.Nickname;

    public string Phone => SliceData.Phone;

    public string Initials => SliceData.ProfileInitials;

    public bool DarkMode => Shell.DarkMode;

    /// <summary>The three flags under the Language row.</summary>
    public bool ShowLanguages
    {
        get => showLanguages;
        private set => SetProperty(ref showLanguages, value);
    }

    public void Relocalize() => OnPropertyChanged(nameof(Greeting));
}
