using DotNative.Cognito;

namespace FaliNamIgrac;

// Accepts only the demo account. Sign-in state lives in memory, so a fresh launch starts signed out.
internal sealed class DemoSessionService : ISessionService
{
    private readonly object gate = new();
#if FNI_SLICE
    // comparisons/fni-slice: all four apps sign in against Shared FakeAuthService and keep the
    // token in session.json (Shared JsonFileStore), so a relaunch opens Home.
    private static FniSlice.Shims.FileStore Stored => FniSlice.Shims.FileStore.Session;
    private bool signedIn = DemoBench.IsEnabled || Stored.Read("token") is not null;
#else
    private bool signedIn = DemoBench.IsEnabled;
#endif

    public bool IsSignedIn
    {
        get
        {
            lock (gate)
                return signedIn;
        }
    }

    public string Email => IsSignedIn ? DemoAccount.Email : "";

#if FNI_SLICE
    public async Task SignInAsync(string email, string password, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);
        try
        {
            var session = await FniSlice
                .Shared.AuthServiceFactory.Create()
                .SignInAsync(email, password, token);
            Stored.Write("token", session);
        }
        catch (FniSlice.Shared.AuthException)
        {
            throw new InvalidOperationException("Email ili lozinka nisu ispravni.");
        }
        lock (gate)
            signedIn = true;
    }
#else
    public Task SignInAsync(string email, string password, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        ArgumentException.ThrowIfNullOrWhiteSpace(password);
        token.ThrowIfCancellationRequested();
        var valid =
            string.Equals(email.Trim(), DemoAccount.Email, StringComparison.OrdinalIgnoreCase)
            && password == DemoAccount.Password;
        // Same exception type and message as SessionService for wrong credentials.
        if (!valid)
            return Task.FromException(
                new InvalidOperationException("Email ili lozinka nisu ispravni.")
            );
        lock (gate)
            signedIn = true;
        return Task.CompletedTask;
    }
#endif

    public Task<AccountInfo> AcceptWebSessionAsync(
        string accessToken,
        string refreshToken,
        int expiresIn,
        string idToken,
        CancellationToken token
    ) => Task.FromException<AccountInfo>(new NotSupportedException(DemoText.Unavailable));

    public Task SignUpAsync(string email, string password, CancellationToken token) =>
        Task.FromException(new NotSupportedException(DemoText.Unavailable));

    public Task ConfirmSignUpAsync(string email, string code, CancellationToken token) =>
        Task.FromException(new NotSupportedException(DemoText.Unavailable));

    public Task<AccountInfo> GetAccountInfoAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!IsSignedIn)
            return Task.FromException<AccountInfo>(
                new InvalidOperationException("Potrebna je prijava.")
            );
        return Task.FromResult(
            new AccountInfo(
                Email: DemoAccount.Email,
                UserId: DemoAccount.Id,
                GivenName: DemoAccount.FirstName,
                FamilyName: DemoAccount.LastName
            )
        );
    }

    public Task RequestPasswordResetAsync(string email, CancellationToken token) =>
        Task.FromException(new NotSupportedException(DemoText.Unavailable));

    public Task ConfirmPasswordResetAsync(
        string email,
        string code,
        string password,
        CancellationToken token
    ) => Task.FromException(new NotSupportedException(DemoText.Unavailable));

    public Task<bool> RestoreAsync(CancellationToken token) => Task.FromResult(IsSignedIn);

    public Task<string> AccessTokenAsync(CancellationToken token) =>
        Task.FromResult(RequireSession("demo-access-token"));

    public Task<string> IdTokenAsync(CancellationToken token) =>
        Task.FromResult(RequireSession("demo-id-token"));

    private string RequireSession(string value)
    {
        if (!IsSignedIn)
            throw new InvalidOperationException("Potrebna je prijava.");
        return value;
    }

    public Task SignOutAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
#if FNI_SLICE
        Stored.Write("token", null);
#endif
        lock (gate)
            signedIn = false;
        return Task.CompletedTask;
    }

    public void Dispose() { }
}

// The demo account is always fully registered, so sign-in goes straight to Home.
internal sealed class DemoRegistrationService(DemoSessionService session) : IRegistrationService
{
    public Task<bool> IsFullyRegisteredAsync(CancellationToken token) =>
        Task.FromResult(session.IsSignedIn);

    public Task ClearTemporaryUserAsync(CancellationToken token) => Task.CompletedTask;

    public Task<RegistrationIdentity?> RestoreTemporaryUserAsync(CancellationToken token) =>
        Task.FromResult<RegistrationIdentity?>(null);

    public Task<RegistrationIdentity?> ResolveSignedInUserAsync(
        AccountInfo account,
        AccountAuthType? authType,
        bool restoringSession,
        CancellationToken token
    ) => Task.FromResult<RegistrationIdentity?>(null);

    public Task<RegistrationChallenge> BeginAsync(RegistrationForm form, CancellationToken token) =>
        Task.FromException<RegistrationChallenge>(new NotSupportedException(DemoText.Unavailable));

    public Task<RegistrationIdentity> ConfirmAsync(
        RegistrationChallenge challenge,
        string code,
        CancellationToken token
    ) => Task.FromException<RegistrationIdentity>(new NotSupportedException(DemoText.Unavailable));

    public Task ConfirmCodeAsync(
        RegistrationChallenge challenge,
        string code,
        CancellationToken token
    ) => Task.FromException(new NotSupportedException(DemoText.Unavailable));

    public Task<RegistrationIdentity> SignInAfterRegistrationAsync(
        RegistrationChallenge challenge,
        CancellationToken token
    ) => Task.FromException<RegistrationIdentity>(new NotSupportedException(DemoText.Unavailable));

    public Task<string?> GetOrCreateTemporaryUserAsync(
        string email,
        AccountAuthType authType,
        CancellationToken token
    ) => Task.FromResult<string?>(null);
}

// Social sign-in would open the real Cognito hosted UI, so it is replaced in demo mode.
internal sealed class DemoHostedUi : ICognitoHostedUi
{
    public Task<CognitoTokens> SignInAsync(
        CognitoProvider provider,
        CancellationToken cancellationToken = default
    ) =>
        Task.FromException<CognitoTokens>(
            new InvalidOperationException(DemoText.SocialUnavailable)
        );
}

// Permission is reported as unsupported, so the token notifier never calls the backend.
internal sealed class DemoNotificationDevice : INotificationDevice
{
    public Task<NotificationPermission> RequestPermissionAsync(CancellationToken token) =>
        Task.FromResult(NotificationPermission.Unsupported);

    public Task<string> GetTokenAsync(CancellationToken token) =>
        Task.FromException<string>(
            new NotSupportedException("Notifications are not available in demo mode.")
        );
}

internal static class DemoText
{
    public const string Unavailable = "Ova funkcija nije dostupna u demo režimu.";
    public const string SocialUnavailable =
        "Prijava preko društvenih mreža nije dostupna u demo režimu.";
}
