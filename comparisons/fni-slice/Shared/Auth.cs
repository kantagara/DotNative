namespace FniSlice.Shared;

public interface IAuthService
{
    /// <summary>Returns a session token, or throws <see cref="AuthException"/>.</summary>
    Task<string> SignInAsync(
        string email,
        string password,
        CancellationToken cancellationToken = default
    );
}

public sealed class AuthException(string message) : Exception(message);

/// <summary>Offline login: demo@fni.app / demo1234.</summary>
public sealed class FakeAuthService : IAuthService
{
    public async Task<string> SignInAsync(
        string email,
        string password,
        CancellationToken cancellationToken = default
    )
    {
        await Task.Delay(250, cancellationToken);
        if (
            string.Equals(email.Trim(), "demo@fni.app", StringComparison.OrdinalIgnoreCase)
            && password == "demo1234"
        )
            return "fake-token-" + Guid.NewGuid().ToString("N");
        throw new AuthException("Invalid email or password.");
    }
}

/// <summary>The comparison is offline: every app signs in against <see cref="FakeAuthService"/>.</summary>
public static class AuthServiceFactory
{
    public static IAuthService Create() => new FakeAuthService();
}
