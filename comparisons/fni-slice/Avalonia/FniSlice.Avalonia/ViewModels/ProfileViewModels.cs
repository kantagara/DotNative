using Avalonia.Media.Imaging;
using FniSlice.Avalonia.Services;
using FniSlice.Shared;

namespace FniSlice.Avalonia.ViewModels;

public sealed class ProfileRowViewModel(string title, Command command)
{
    public string Title { get; } = title;

    public Command Command { get; } = command;
}

public sealed class ProfileTabViewModel : ObservableObject
{
    private readonly ShellViewModel shell;
    private Bitmap? photo;

    public ProfileTabViewModel(ShellViewModel shell)
    {
        this.shell = shell;
        FirstRows =
        [
            new ProfileRowViewModel("Add or change a sport", new Command(() => shell.ShowToast("Not part of this demo"))),
            new ProfileRowViewModel("Edit your information", new Command(() => shell.ShowToast("Not part of this demo"))),
        ];
        LastRows =
        [
            new ProfileRowViewModel("Language", new Command(shell.OpenLanguage)),
            new ProfileRowViewModel("Terms of service", new Command(() => _ = OpenUrlAsync(TermsUrl))),
            new ProfileRowViewModel("Privacy policy", new Command(() => _ = OpenUrlAsync(PrivacyUrl))),
            new ProfileRowViewModel("Ad privacy settings", new Command(() => shell.ShowToast("Not part of this demo"))),
            new ProfileRowViewModel("Sign out", new Command(SignOut)),
        ];
    }

    private const string TermsUrl = "https://fali-nam-igrac-documents-new.s3.amazonaws.com/FNI_Uslovi_koriscenja.pdf";
    private const string PrivacyUrl = "https://fali-nam-igrac-documents-new.s3.amazonaws.com/FNI_Politika_privatnosti.pdf";

    /// <summary>Set by the view: opens a URL in the system browser.</summary>
    public Func<string, Task>? OpenUrl { get; set; }

    public IReadOnlyList<ProfileRowViewModel> FirstRows { get; }

    public IReadOnlyList<ProfileRowViewModel> LastRows { get; }

    public string Greeting => "Hello, " + SliceData.FirstName;

    public string Nickname => SliceData.Nickname;

    public string Phone => SliceData.Phone;

    public string Initials => SliceData.ProfileInitials;

    /// <summary>Picked photo; null shows the initials.</summary>
    public Bitmap? Photo
    {
        get => photo;
        set
        {
            if (SetProperty(ref photo, value))
                OnPropertyChanged(nameof(HasNoPhoto));
        }
    }

    public bool HasNoPhoto => photo is null;

    public bool DarkMode
    {
        get => shell.DarkMode;
        set
        {
            shell.DarkMode = value;
            OnPropertyChanged();
        }
    }

    private async Task OpenUrlAsync(string url)
    {
        if (OpenUrl is not null)
            await OpenUrl(url);
    }

    private void SignOut()
    {
        shell.Platform.SecureStore.Remove("token");
        shell.Replace(new LandingViewModel(shell));
    }
}
