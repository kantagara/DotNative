using Amazon;
using Amazon.CognitoIdentityProvider;
using Amazon.Extensions.CognitoAuthentication;
using Amazon.Runtime;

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

/// <summary>AWS Cognito user pool sign-in (SRP), the same library FNI uses.</summary>
public sealed class CognitoAuthService(string region, string poolId, string clientId) : IAuthService
{
    public async Task<string> SignInAsync(
        string email,
        string password,
        CancellationToken cancellationToken = default
    )
    {
        using var provider = new AmazonCognitoIdentityProviderClient(
            new AnonymousAWSCredentials(),
            RegionEndpoint.GetBySystemName(region)
        );
        var pool = new CognitoUserPool(poolId, clientId, provider);
        var user = new CognitoUser(email, clientId, pool, provider);
        try
        {
            var result = await user.StartWithSrpAuthAsync(
                new InitiateSrpAuthRequest { Password = password },
                cancellationToken
            );
            return result.AuthenticationResult?.IdToken
                ?? throw new AuthException("Additional sign-in steps are required.");
        }
        catch (AmazonCognitoIdentityProviderException e)
        {
            throw new AuthException(e.Message);
        }
    }
}

public static class AuthServiceFactory
{
    public static IAuthService Create()
    {
        var pool = Environment.GetEnvironmentVariable("FNI_POOL_ID");
        var client = Environment.GetEnvironmentVariable("FNI_CLIENT_ID");
        var region = Environment.GetEnvironmentVariable("FNI_REGION") ?? "eu-central-1";
        return string.IsNullOrEmpty(pool) || string.IsNullOrEmpty(client)
            ? new FakeAuthService()
            : new CognitoAuthService(region, pool, client);
    }
}
