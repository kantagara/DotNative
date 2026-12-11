using System.Text.Json;
using System.Text.Json.Serialization;

namespace FniSlice.Shared;

/// <summary>Plain preferences (language, theme, notifications switch).</summary>
public interface IKeyValueStore
{
    string? Get(string key);
    void Set(string key, string value);
}

/// <summary>Session storage (the sign-in token).</summary>
public interface ISecureStore
{
    Task<string?> GetAsync(string key);
    Task SetAsync(string key, string value);
    void Remove(string key);
}

/// <summary>
/// The one storage implementation every app in the comparison uses for both interfaces:
/// a JSON object of strings in an app-private file, rewritten atomically on each change.
/// No keychain, keystore or platform preferences API, so all four apps do the same work.
/// </summary>
public sealed class JsonFileStore(string path) : IKeyValueStore, ISecureStore
{
    private readonly object gate = new();
    private Dictionary<string, string>? values;

    /// <summary>preferences.json or session.json inside <paramref name="directory"/>.</summary>
    public static JsonFileStore Preferences(string directory) =>
        new(Path.Combine(directory, "preferences.json"));

    public static JsonFileStore Session(string directory) =>
        new(Path.Combine(directory, "session.json"));

    public string? Get(string key)
    {
        lock (gate)
            return Load().GetValueOrDefault(key);
    }

    public void Set(string key, string value)
    {
        lock (gate)
        {
            Load()[key] = value;
            Save();
        }
    }

    public void Remove(string key)
    {
        lock (gate)
            if (Load().Remove(key))
                Save();
    }

    public void Clear()
    {
        lock (gate)
        {
            Load().Clear();
            Save();
        }
    }

    public IReadOnlyDictionary<string, string> All()
    {
        lock (gate)
            return new Dictionary<string, string>(Load());
    }

    public Task<string?> GetAsync(string key) => Task.FromResult(Get(key));

    public Task SetAsync(string key, string value)
    {
        Set(key, value);
        return Task.CompletedTask;
    }

    private Dictionary<string, string> Load()
    {
        if (values is not null)
            return values;
        try
        {
            if (File.Exists(path))
                values = JsonSerializer.Deserialize(
                    File.ReadAllText(path),
                    JsonFileStoreJson.Default.DictionaryStringString
                );
        }
        catch (Exception error) when (error is IOException or JsonException)
        {
            values = null;
        }
        return values ??= new(StringComparer.Ordinal);
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        File.WriteAllText(
            temporary,
            JsonSerializer.Serialize(values!, JsonFileStoreJson.Default.DictionaryStringString)
        );
        File.Move(temporary, path, overwrite: true);
    }
}

[JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class JsonFileStoreJson : JsonSerializerContext;
