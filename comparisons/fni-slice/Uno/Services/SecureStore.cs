using FniSlice.Shared;

namespace FniSlice.Uno.Services;

/// <summary>Session token storage. The platform half (Keychain / EncryptedSharedPreferences) lives in Platforms/.</summary>
public sealed class SecureStore : ISecureStore
{
    public Task<string?> GetAsync(string key) => Task.FromResult(Native.SecureRead(key));

    public Task SetAsync(string key, string value)
    {
        Native.SecureWrite(key, value);
        return Task.CompletedTask;
    }

    public void Remove(string key) => Native.SecureDelete(key);
}
