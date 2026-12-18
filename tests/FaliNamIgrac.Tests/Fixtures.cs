using System.Collections.Concurrent;
using DotNative;
using DotNative.Cognito;
using DotNative.Plugins;
using DotNative.Svg;
using DotNative.Toast;
using FaliNamIgrac;

sealed class Fixture : IDisposable
{
    public Dispatcher Dispatcher { get; } = new();
    public FakeSession Auth { get; } = new();
    public FakeRegistration Registration { get; } = new();
    public FakeGames Api { get; } = new();
    public PresentationState Presentation { get; } = new();
    public PlatformChannels Channels { get; }
    public SessionNotifier Session { get; }
    public CatalogNotifier Catalog { get; }
    public LoginFormNotifier Login { get; }
    public RegistrationFormNotifier Form { get; }
    public RecoveryController Recovery { get; }
    public AuthRouter Router { get; }

    public void SignIn(PlayerProfile? profile = null)
    {
        Api.CurrentProfile = profile ?? FakeGames.Profile;
        Registration.Identity = null;
        Dispatcher.Finish(Session.SignInAsync("fixture@example.com", "fixture", default));
    }

    public Fixture()
    {
        Channels = new(Dispatcher, null);
        Session = new(Dispatcher, Auth, Registration, Api);
        Catalog = new(Dispatcher, Session, Api, Presentation);
        Login = new(Dispatcher);
        Form = new(Dispatcher, Registration, Session);
        Recovery = new(Auth, Dispatcher);
        Router = new(
            Presentation,
            Session,
            Auth,
            new SocialAuthentication(new UnusedHostedUi()),
            new SilentToast(),
            Login,
            Form,
            Recovery
        );
    }

    public UiContext Ui(NativePlatform platform, IThemeData? theme = null) =>
        new(
            Presentation,
            new FakeTheme(theme),
            Dispatcher,
            new(platform),
            Channels,
            null!,
            new SilentToast(),
            Router
        );

    public void Dispose() => Channels.Dispose();
}

sealed class SilentToast : IToast
{
    public Task ShowAsync(string message, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}

sealed class Dispatcher : IUiDispatcher
{
    private readonly int thread = Environment.CurrentManagedThreadId;
    private readonly ConcurrentQueue<Action> queue = new();

    public bool CheckAccess() => Environment.CurrentManagedThreadId == thread;

    public void Post(Action action) => queue.Enqueue(action);

    public void Drain()
    {
        while (queue.TryDequeue(out var action))
            action();
    }

    public void Finish(Task task)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!task.IsCompleted && DateTime.UtcNow < deadline)
        {
            Drain();
            Thread.Sleep(1);
        }
        if (!task.IsCompleted)
            throw new TimeoutException();
        task.GetAwaiter().GetResult();
        Drain();
    }
}

sealed class Sink : ICommandTransport
{
    public void Flush(ReadOnlySpan<byte> buffer) { }
}

sealed class Probe(Func<Element> build) : Component
{
    public int Builds { get; private set; }

    public override Element Build()
    {
        Builds++;
        return build();
    }
}

sealed class RouteProbe(UiContext ui) : ScreenComponent(ui)
{
    public State<string> Text { get; } = new("route");
    public int Builds { get; private set; }
    public int Leaves { get; private set; }

    public override Element Build()
    {
        Builds++;
        return new Text(Text.Value);
    }

    public override void Leave() => Leaves++;
}

sealed class FakeTheme(IThemeData? theme = null) : IThemeController
{
    public State<IThemeData> Current { get; } = new(theme ?? ThemeData.Light);

    public Task LoadAsync(CancellationToken token) => Task.CompletedTask;

    public Task SetAsync(ThemeMode mode, CancellationToken token) => Task.CompletedTask;
}

sealed class FakeSession : ISessionService
{
    public Func<Task> SignIn = () => Task.CompletedTask;
    public int SignIns;
    public bool IsSignedIn => true;
    public string Email => "test@example.com";

    public Task SignInAsync(string email, string password, CancellationToken token)
    {
        SignIns++;
        return SignIn();
    }

    public Task<bool> RestoreAsync(CancellationToken token) => Task.FromResult(true);

    public Task<AccountInfo> GetAccountInfoAsync(CancellationToken token) =>
        Task.FromResult(new AccountInfo(Email));

    public Task SignOutAsync(CancellationToken token) => Task.CompletedTask;

    public Task<AccountInfo> AcceptWebSessionAsync(
        string accessToken,
        string refreshToken,
        int expiresIn,
        string idToken,
        CancellationToken token
    ) => GetAccountInfoAsync(token);

    public Task SignUpAsync(string email, string password, CancellationToken token) =>
        Task.CompletedTask;

    public Task ConfirmSignUpAsync(string email, string code, CancellationToken token) =>
        Task.CompletedTask;

    public Task RequestPasswordResetAsync(string email, CancellationToken token) =>
        Task.CompletedTask;

    public Task ConfirmPasswordResetAsync(
        string email,
        string code,
        string password,
        CancellationToken token
    ) => Task.CompletedTask;

    public Task<string> AccessTokenAsync(CancellationToken token) => Task.FromResult("unused");

    public Task<string> IdTokenAsync(CancellationToken token) => Task.FromResult("unused");

    public void Dispose() { }
}

sealed class FakeRegistration : IRegistrationService
{
    public RegistrationIdentity? Identity;

    public Task ClearTemporaryUserAsync(CancellationToken token) => Task.CompletedTask;

    public Task<RegistrationIdentity?> RestoreTemporaryUserAsync(CancellationToken token) =>
        Task.FromResult(Identity);

    public Task<RegistrationIdentity?> ResolveSignedInUserAsync(
        AccountInfo account,
        AccountAuthType? authType,
        bool restoringSession,
        CancellationToken token
    ) => Task.FromResult(Identity);

    public Task<RegistrationChallenge> BeginAsync(RegistrationForm form, CancellationToken token) =>
        throw new NotSupportedException();

    public Task<RegistrationIdentity> ConfirmAsync(
        RegistrationChallenge challenge,
        string code,
        CancellationToken token
    ) => throw new NotSupportedException();

    public Task ConfirmCodeAsync(
        RegistrationChallenge challenge,
        string code,
        CancellationToken token
    ) => Task.CompletedTask;

    public Task<RegistrationIdentity> SignInAfterRegistrationAsync(
        RegistrationChallenge challenge,
        CancellationToken token
    ) => Task.FromResult(Identity!);

    public Task<string?> GetOrCreateTemporaryUserAsync(
        string email,
        AccountAuthType authType,
        CancellationToken token
    ) => Task.FromResult<string?>("42");
}

sealed class FakeGames : IGamesApi
{
    public static readonly PlayerProfile Profile = new("player", "Player", 44, 20, 25);
    public PlayerProfile CurrentProfile { get; set; } = Profile;
    public static readonly Game Game = new(
        "game",
        "Court",
        DateTimeOffset.UnixEpoch,
        "10:00",
        "11:00",
        2,
        1,
        5,
        100,
        "RSD",
        "Player",
        "Info"
    );
    public Func<Task<IReadOnlyList<Game>>> List = () =>
        Task.FromResult<IReadOnlyList<Game>>([Game]);
    public int ListCalls,
        ProfileCalls;
    public int ApplyCalls;
    public (string User, int Sport, int Page, bool Passed) MyRequest;
    public bool FailDetails = false;

    public Task<PlayerProfile> ProfileAsync(CancellationToken token)
    {
        ProfileCalls++;
        return Task.FromResult(CurrentProfile);
    }

    public Task<IReadOnlyList<Game>> ListAsync(
        PlayerProfile user,
        int sport,
        int page,
        CancellationToken token
    )
    {
        ListCalls++;
        return List();
    }

    public Task<IReadOnlyList<Game>> MyGamesAsync(
        PlayerProfile user,
        int sport,
        int page,
        bool passed,
        CancellationToken token
    )
    {
        MyRequest = (user.Id, sport, page, passed);
        return List();
    }

    public Task<GameDetails> DetailsAsync(string id, CancellationToken token) =>
        FailDetails
            ? Task.FromException<GameDetails>(new HttpRequestException())
            : Task.FromResult(new GameDetails(Game, ["Player"]));

    public Task ApplyAsync(string id, string userId, CancellationToken token)
    {
        ApplyCalls++;
        return Task.CompletedTask;
    }
}

sealed class FakeProfile : IProfileService
{
    public Task<bool> IsNicknameAvailableAsync(string nickname, CancellationToken token) =>
        Task.FromResult(true);

    public Task<string> CreateAsync(NewProfile profile, CancellationToken token) =>
        Task.FromResult("player");

    public Task UploadPhotoAsync(string userId, byte[] photo, CancellationToken token) =>
        Task.CompletedTask;
}

sealed class FakePlaces : IPlacesService
{
    public Task<IReadOnlyList<PlaceSuggestion>> SearchAsync(string text, CancellationToken token) =>
        Task.FromResult<IReadOnlyList<PlaceSuggestion>>([]);

    public Task<SelectedPlace> GetDetailsAsync(PlaceSuggestion place, CancellationToken token) =>
        Task.FromResult(new SelectedPlace("Belgrade", 44, 20));
}

sealed class UnusedHostedUi : ICognitoHostedUi
{
    public Task<CognitoTokens> SignInAsync(
        CognitoProvider provider,
        CancellationToken cancellationToken = default
    ) => throw new InvalidOperationException("Social sign-in is not part of this test.");
}

sealed class OrbitSink : ICommandTransport
{
    public List<byte> Operations { get; } = [];

    public void Flush(ReadOnlySpan<byte> buffer)
    {
        var cursor = 16;
        while (cursor < buffer.Length)
        {
            Operations.Add(buffer[cursor]);
            cursor +=
                5
                + checked(
                    (int)
                        System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(
                            buffer[(cursor + 1)..]
                        )
                );
        }
    }
}

sealed class RatingService : IMyAppointmentsService
{
    public Task<AppointmentSnapshot> LoadAsync(string id, int user, CancellationToken token) =>
        Task.FromResult(
            new AppointmentSnapshot(
                id,
                42,
                "Organizer",
                new DateTime(2020, 1, 1),
                TimeSpan.Zero,
                TimeSpan.FromHours(1),
                1,
                false,
                false,
                [new(7, "Accepted", "ACCEPTED"), new(8, "Pending", "PENDING")]
            )
        );

    public Task ExecuteAsync(
        string id,
        int user,
        AppointmentCommand command,
        CancellationToken token
    ) => throw new Exception("Rendering must not submit ratings");
}

sealed class RatingText : IAppointmentText
{
    public string Action(AppointmentAction value) => value.ToString();

    public string Status(AppointmentRole value) => value.ToString();

    public string Confirm(AppointmentAction value) => value.ToString();

    public string Error(AppointmentProblem value) => value.ToString();

    public string Loading => "Loading";
    public string Retry => "Retry";
    public string Cancel => "Cancel";
    public string ConfirmButton => "Confirm";
    public string Edit => "Edit";
    public string Chat => "Chat";
    public string Deleted => "Deleted";
    public string Rated => "Rated";
}
