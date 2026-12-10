using FniSlice.Shared;

namespace FniSlice.Avalonia.ViewModels;

/// <summary>Sign-ups made in this session. Players and missing counts derive from the Shared game.</summary>
public static class CatalogState
{
    private static readonly HashSet<int> Joined = new();

    /// <summary>Raised after any sign-up so every list can refresh.</summary>
    public static event Action? Changed;

    public static bool IsJoined(int gameId) => Joined.Contains(gameId);

    public static void Join(int gameId)
    {
        if (Joined.Add(gameId))
            Changed?.Invoke();
    }

    public static int Players(Game game) => game.Players + (Joined.Contains(game.Id) ? 1 : 0);

    public static int Missing(Game game) => Math.Max(0, game.Capacity - Players(game));
}
