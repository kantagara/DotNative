namespace FaliNamIgrac;

internal sealed class DemoAccountService(DemoStore store) : IAccountService
{
    public Task<AccountData> LoadAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (store.Gate)
            return Task.FromResult(store.Account);
    }

    public Task SaveAsync(AccountData account, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (store.Gate)
            // The demo identity is fixed; only the editable profile fields change.
            store.Account = account with
            {
                Id = DemoAccount.Id,
            };
        return Task.CompletedTask;
    }
}

internal sealed class DemoProfileService : IProfileService
{
    public Task<bool> IsNicknameAvailableAsync(string nickname, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(
            !string.Equals(
                nickname.Trim(),
                DemoAccount.Nickname,
                StringComparison.OrdinalIgnoreCase
            )
        );
    }

    public Task<string> CreateAsync(NewProfile profile, CancellationToken token) =>
        Task.FromException<string>(
            new NotSupportedException("Profile creation is not available in demo mode.")
        );

    public Task UploadPhotoAsync(string userId, byte[] photo, CancellationToken token) =>
        Task.FromException(
            new NotSupportedException("Photo upload is not available in demo mode.")
        );
}

internal sealed class DemoPlacesService : IPlacesService
{
    // Returns the matching Belgrade places, or three suggestions when nothing matches.
    public Task<IReadOnlyList<PlaceSuggestion>> SearchAsync(string text, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var term = text.Trim();
        if (term.Length == 0)
            return Task.FromResult<IReadOnlyList<PlaceSuggestion>>([]);
        var matches = DemoPlaces
            .All.Where(place => place.Address.Contains(term, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (matches.Count == 0)
            matches = DemoPlaces.All.Take(3).ToList();
        return Task.FromResult<IReadOnlyList<PlaceSuggestion>>(
            matches.Select(place => new PlaceSuggestion(place.Address, place.Id)).ToArray()
        );
    }

    public Task<SelectedPlace> GetDetailsAsync(PlaceSuggestion place, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var match = DemoPlaces.All.FirstOrDefault(candidate => candidate.Id == place.Id);
        return match is null
            ? Task.FromException<SelectedPlace>(new KeyNotFoundException("Unknown demo place."))
            : Task.FromResult(new SelectedPlace(match.Address, match.Latitude, match.Longitude));
    }
}
