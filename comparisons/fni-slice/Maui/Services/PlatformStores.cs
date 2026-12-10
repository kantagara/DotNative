using FniSlice.Shared;
using Microsoft.Maui.Storage;

namespace FniSlice.Maui.Services;

/// <summary>Preferences (MAUI Essentials).</summary>
public sealed class MauiKeyValueStore : IKeyValueStore
{
	public string? Get(string key) => Preferences.Default.Get(key, (string?)null);

	public void Set(string key, string value) => Preferences.Default.Set(key, value);
}

/// <summary>SecureStorage (MAUI Essentials): Keychain on iOS, Keystore on Android.</summary>
public sealed class MauiSecureStore : ISecureStore
{
	public Task<string?> GetAsync(string key) => SecureStorage.Default.GetAsync(key);

	public Task SetAsync(string key, string value) => SecureStorage.Default.SetAsync(key, value);

	public void Remove(string key) => SecureStorage.Default.Remove(key);
}
