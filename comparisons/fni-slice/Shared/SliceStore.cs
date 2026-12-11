namespace FniSlice.Shared;

public enum GameSort
{
    Closest,
    PriceAscending,
    PriceDescending,
    Earliest,
    Latest,
}

/// The Home toolbar's state: sport (null = all), price per player range, distance and order.
public sealed record GameQuery(
    string? SportId = null,
    decimal? MinPrice = null,
    decimal? MaxPrice = null,
    double MaxKm = 100,
    GameSort Sort = GameSort.Closest
);

/// <summary>
/// What the user did while the app runs (sign-ups, sent messages) and the one implementation
/// of listing, filtering and ordering, so the four apps show the same rows in the same order.
/// In memory only: a relaunch starts from the fixtures again. Call from the UI thread.
/// </summary>
public static class SliceStore
{
    /// The demo player's home position; distances are measured from it.
    public const double HomeLatitude = 44.80;
    public const double HomeLongitude = 20.46;

    private static readonly HashSet<int> Joined = [];
    private static readonly Dictionary<int, List<ChatMessage>> Sent = [];

    /// Raised after a sign-up or a sent message.
    public static event Action? Changed;

    public static IReadOnlyList<Game> Games(GameQuery query)
    {
        var matches = Fixtures.Games.Where(game =>
            (query.SportId is null || game.SportId == query.SportId)
            && (query.MinPrice is null || game.Price >= query.MinPrice)
            && (query.MaxPrice is null || game.Price <= query.MaxPrice)
            && DistanceKm(game) <= query.MaxKm
        );
        var ordered = query.Sort switch
        {
            GameSort.PriceAscending => matches.OrderBy(game => game.Price),
            GameSort.PriceDescending => matches.OrderByDescending(game => game.Price),
            GameSort.Earliest => matches.OrderBy(game => game.StartsAt),
            GameSort.Latest => matches.OrderByDescending(game => game.StartsAt),
            _ => matches.OrderBy(DistanceKm),
        };
        return ordered.ThenBy(game => game.Id).ToList();
    }

    /// Games the user signed up for, earliest first.
    public static IReadOnlyList<Game> MyGames(string? sportId = null) =>
        Fixtures
            .Games.Where(game =>
                Joined.Contains(game.Id) && (sportId is null || game.SportId == sportId)
            )
            .OrderBy(game => game.StartsAt)
            .ThenBy(game => game.Id)
            .ToList();

    public static bool IsSignedUp(Game game) => Joined.Contains(game.Id);

    /// False when the user already signed up for the game.
    public static bool SignUp(Game game)
    {
        if (!Joined.Add(game.Id))
            return false;
        Changed?.Invoke();
        return true;
    }

    public static int Players(Game game) => game.Players + (IsSignedUp(game) ? 1 : 0);

    public static int Missing(Game game) => Math.Max(0, game.Capacity - Players(game));

    /// Signed-up players, the user last when signed up.
    public static IReadOnlyList<string> PlayerNames(Game game) =>
        IsSignedUp(game)
            ? [.. SliceData.PlayerNames(game), SliceData.Me]
            : SliceData.PlayerNames(game);

    public static double DistanceKm(Game game)
    {
        const double earthRadiusKm = 6371;
        var dLat = (game.Latitude - HomeLatitude) * Math.PI / 180;
        var dLon = (game.Longitude - HomeLongitude) * Math.PI / 180;
        var sinLat = Math.Sin(dLat / 2);
        var sinLon = Math.Sin(dLon / 2);
        var a =
            sinLat * sinLat
            + Math.Cos(HomeLatitude * Math.PI / 180)
                * Math.Cos(game.Latitude * Math.PI / 180)
                * sinLon
                * sinLon;
        return 2 * earthRadiusKm * Math.Asin(Math.Sqrt(a));
    }

    /// Rooms whose name contains the search text, newest message first.
    public static IReadOnlyList<Chat> Chats(string search = "")
    {
        var term = search.Trim();
        return Fixtures
            .Chats.Where(chat => chat.Name.Contains(term, StringComparison.OrdinalIgnoreCase))
            .Select(chat => chat with { LastMessage = LastMessage(chat) })
            .OrderByDescending(chat => chat.LastMessage.SentAt)
            .ThenBy(chat => chat.Id)
            .ToList();
    }

    public static ChatMessage LastMessage(Chat chat) =>
        Sent.TryGetValue(chat.Id, out var sent)
            ? sent[^1]
            : Fixtures.Chats[chat.Id - 1].LastMessage;

    /// The room's history, oldest first, with what the user sent at the end.
    public static IReadOnlyList<ChatMessage> Messages(Chat chat)
    {
        var history = SliceData.Messages(Fixtures.Chats[chat.Id - 1]);
        return Sent.TryGetValue(chat.Id, out var sent) ? [.. history, .. sent] : history;
    }

    private static DateTime? newestFixture;
    private static DateTime lastSentAt = DateTime.MinValue;

    /// Newer than every fixture message and every earlier send, so a sent message always
    /// sorts last in its room and moves the room to the top of the list.
    private static DateTime NextSentAt()
    {
        newestFixture ??= Fixtures
            .Chats.SelectMany(chat => SliceData.Messages(chat).Select(m => m.SentAt))
            .Concat(Fixtures.Chats.Select(chat => chat.LastMessage.SentAt))
            .Max();
        var newest = newestFixture.Value > lastSentAt ? newestFixture.Value : lastSentAt;
        var at = DateTime.Now > newest ? DateTime.Now : newest.AddMinutes(1);
        return lastSentAt = at;
    }

    public static ChatMessage Send(Chat chat, string text)
    {
        var message = new ChatMessage(SliceData.Me, text, NextSentAt());
        if (!Sent.TryGetValue(chat.Id, out var sent))
            Sent[chat.Id] = sent = [];
        sent.Add(message);
        Changed?.Invoke();
        return message;
    }
}
