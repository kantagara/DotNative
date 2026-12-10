namespace FniSlice.Shared;

/// <summary>Deterministic data: identical on every run and in every framework.</summary>
public static class Fixtures
{
    /// The real app's sport catalog, in its order (Samples/FaliNamIgrac/Core/FniSports.cs).
    public static readonly IReadOnlyList<Sport> Sports =
    [
        new("football", "football.png"),
        new("basketball", "basketball.png"),
        new("tennis", "tennis.png"),
        new("table_tennis", "table_tennis.png"),
        new("badminton", "badminton.png"),
        new("padel", "padel.png"),
        new("handball", "handball.png"),
        new("volleyball", "volleyball.png"),
        new("running", "running.png"),
        new("cycling", "cycling.png"),
        new("hiking", "hiking.png"),
        new("swimming", "swimming.png"),
        new("e_games", "egames.png"),
        new("board_games", "board_games.png"),
    ];

    private static readonly string[] Places =
    [
        "Ada Ciganlija",
        "Tašmajdan",
        "Kalemegdan",
        "Banjica",
        "Košutnjak",
        "Novi Beograd Blok 45",
        "Zemun Kej",
        "Dorćol Sport Hall",
        "Voždovac Arena",
        "Zvezdara Park",
    ];

    internal static readonly string[] Names =
    [
        "Marko Petrović",
        "Ana Jovanović",
        "Nikola Ilić",
        "Jelena Marković",
        "Stefan Đorđević",
        "Milica Stojanović",
        "Luka Nikolić",
        "Sara Pavlović",
        "Filip Popović",
        "Teodora Kostić",
        "Petar Savić",
        "Ivana Tomić",
        "Vuk Lazić",
        "Mina Radović",
        "Aleksa Simić",
        "Tijana Vasić",
        "Milan Todorović",
        "Katarina Mitić",
        "Bojan Ristić",
        "Jovana Milosavljević",
        "Dušan Vasiljević",
        "Lazar Antić",
        "Marija Živković",
        "Uroš Stanković",
    ];

    private static readonly int[] Capacities = [4, 6, 8, 10, 12, 14, 16, 20];

    internal static readonly string[] Lines =
    [
        "See you at 7?",
        "I'll bring the ball.",
        "Court is booked.",
        "Running late, 10 min.",
        "Who else is coming?",
        "Great game today!",
        "Same time next week?",
        "Parking is behind the hall.",
    ];

    public static readonly UserProfile Profile = new("Demo Player", "demo@fni.app");

    public static readonly IReadOnlyList<Game> Games = CreateGames(2000);

    public static readonly IReadOnlyList<Chat> Chats = CreateChats(60);

    public static Sport SportOf(Game game) => Sports.First(s => s.Id == game.SportId);

    // Like the real app's demo data: every game has open spots, a price and a daytime start.
    private static List<Game> CreateGames(int count)
    {
        var start = new DateTime(2027, 1, 4, 0, 0, 0, DateTimeKind.Local);
        var games = new List<Game>(count);
        for (var i = 0; i < count; i++)
        {
            var sport = Sports[i % Sports.Count];
            var place = Places[(i * 7) % Places.Length];
            var capacity = Capacities[i % Capacities.Length];
            games.Add(
                new Game(
                    i + 1,
                    $"{Strings.SportName(sport.Id, "en")} #{i + 1}",
                    sport.Id,
                    place,
                    44.78 + (i % 50) * 0.001,
                    20.44 + (i % 37) * 0.001,
                    start.AddDays(i * 11 % 30).AddHours(8 + i * 5 % 13),
                    2 + i * 5 % (capacity - 2),
                    capacity,
                    200m + 50m * (i * 7 % 21),
                    $"Friendly {Strings.SportName(sport.Id, "en").ToLowerInvariant()} game at {place}. All levels welcome."
                )
            );
        }
        return games;
    }

    private static List<Chat> CreateChats(int count)
    {
        var now = new DateTime(2027, 1, 3, 18, 0, 0, DateTimeKind.Local);
        var chats = new List<Chat>(count);
        for (var i = 0; i < count; i++)
        {
            var group = i % 3 == 0;
            var name = group ? $"{Places[i % Places.Length]} group" : Names[i % Names.Length];
            chats.Add(
                new Chat(
                    i + 1,
                    name,
                    new ChatMessage(
                        group ? Names[(i + 3) % Names.Length] : name,
                        Lines[i % Lines.Length],
                        now.AddMinutes(-i * 37)
                    )
                )
                {
                    IsGroup = group,
                }
            );
        }
        return chats;
    }
}
