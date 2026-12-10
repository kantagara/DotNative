using FniSlice.Shared;
using Windows.Storage;

namespace FniSlice.Uno.Services;

/// <summary>Plain preferences via the WinRT ApplicationData.LocalSettings API.</summary>
public sealed class SettingsStore : IKeyValueStore
{
    public string? Get(string key) =>
        ApplicationData.Current.LocalSettings.Values.TryGetValue(key, out var value) ? value as string : null;

    public void Set(string key, string value) =>
        ApplicationData.Current.LocalSettings.Values[key] = value;
}
