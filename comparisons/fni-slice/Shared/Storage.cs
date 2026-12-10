namespace FniSlice.Shared;

/// <summary>Plain preferences (language, notifications switch). Each app implements it with its platform plugin.</summary>
public interface IKeyValueStore
{
    string? Get(string key);
    void Set(string key, string value);
}

/// <summary>Secure storage (session token). Each app implements it with its platform plugin.</summary>
public interface ISecureStore
{
    Task<string?> GetAsync(string key);
    Task SetAsync(string key, string value);
    void Remove(string key);
}
