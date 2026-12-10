namespace FniSlice.Shared;

/// Extra deterministic data the real FNI screens show (see PARITY.md).
public static class SliceData
{
    public const string FirstName = "Demo";
    public const string Nickname = "demo";
    public const string Phone = "+381601234567";
    public const string ProfileInitials = "DP";
    public const string Me = "Demo Player";
    public const int DurationMinutes = 60;

    private static readonly string[] Terrains = ["parquet", "concrete", "clinker", "grass", "sand"];

    /// Field surface and "indoor"/"outdoor"; the values are also the Texts keys of their labels.
    public static string Terrain(Game game) => Terrains[game.Id % Terrains.Length];

    public static string Venue(Game game) => game.Id % 2 == 0 ? "indoor" : "outdoor";

    /// ARB key of the sport's name in <see cref="Texts"/> ("football", "tableTennis", "eGames", ...).
    public static string SportTextKey(string sportId) =>
        sportId switch
        {
            "table_tennis" => "tableTennis",
            "e_games" => "eGames",
            "board_games" => "boardGames",
            _ => sportId,
        };

    /// Card thumbnail by sport (Samples/FaliNamIgrac/Features/Catalog/Ui/HomeGameCard.cs, Thumbnail()).
    public static string Thumbnail(Game game) =>
        "thumbnails/"
        + game.SportId switch
        {
            "football" => "football_one.jpeg",
            "basketball" => "basketball_parquete_one.jpeg",
            "tennis" => "tennis_outdoor_grass_one.jpeg",
            "table_tennis" => "table_tennis.jpeg",
            "badminton" => "badmintonOutdoorOne.jpeg",
            "volleyball" => "volleyball_concrete_one.jpeg",
            "padel" => "padelOutdoor.jpeg",
            "handball" => "handballOutdoorOne.jpeg",
            "running" => "running_1.jpeg",
            "cycling" => "cycling_1.jpeg",
            "hiking" => "hiking_1.jpeg",
            "swimming" => "swimming_1.jpeg",
            "e_games" => "egames_1.jpeg",
            "board_games" => "board_games_1.jpeg",
            _ => "football_one.jpeg",
        };

    /// The one toast for everything the seven screens link to but the comparison leaves out.
    public static string NotInDemo(string lang) =>
        lang switch
        {
            "sr" => "Nije deo ovog demoa",
            "ru" => "Не входит в это демо",
            _ => "Not part of this demo",
        };

    public static int Missing(Game game) => Math.Max(0, game.Capacity - game.Players);

    public static decimal PerPlayerPrice(Game game) => game.Price;

    public static decimal TotalPrice(Game game) => game.Price * game.Capacity;

    public static string Organizer(Game game) => Fixtures.Names[game.Id % Fixtures.Names.Length];

    /// Names of the players already signed up (length == game.Players).
    public static IReadOnlyList<string> PlayerNames(Game game) =>
        Enumerable
            .Range(0, game.Players)
            .Select(i => Fixtures.Names[(game.Id + i + 1) % Fixtures.Names.Length])
            .ToList();

    public static string Initials(string name) =>
        string.Concat(
            name.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Take(2)
                .Select(w => char.ToUpperInvariant(w[0]))
        );

    /// 10–30 messages for a chat, oldest first; the last equals chat.LastMessage.
    public static IReadOnlyList<ChatMessage> Messages(Chat chat)
    {
        var count = 10 + chat.Id * 7 % 21;
        var messages = new List<ChatMessage>(count);
        for (var i = 0; i < count - 1; i++)
        {
            var author =
                (chat.Id + i) % 3 == 0 ? Me
                : chat.IsGroup ? Fixtures.Names[(chat.Id + i) % Fixtures.Names.Length]
                : chat.Name;
            messages.Add(
                new ChatMessage(
                    author,
                    Fixtures.Lines[(chat.Id + i) % Fixtures.Lines.Length],
                    chat.LastMessage.SentAt.AddMinutes(-(count - 1 - i) * 11)
                )
            );
        }
        messages.Add(chat.LastMessage);
        return messages;
    }
}
