// The slice's demo data: the same rows the MAUI, Avalonia and Uno slices show, taken from
// comparisons/fni-slice/Shared (Fixtures, SliceData, SliceStore) and handed to FaliNamIgrac's
// own demo services in the shapes they expect. Replaces the app's Demo/DemoStore.cs and
// Demo/DemoCatalog.cs, which generate their own random data.
using System.Globalization;
using FniSlice.Shared;
using SharedGame = FniSlice.Shared.Game;

namespace FaliNamIgrac;

internal static class DemoAccount
{
    public const string Email = "demo@fni.app";
    public const string Password = "demo1234";
    public const string Id = "1001";
    public const string FirstName = SliceData.FirstName;
    public const string LastName = "Player";
    public const string Nickname = SliceData.Nickname;
    public const double Latitude = SliceStore.HomeLatitude;
    public const double Longitude = SliceStore.HomeLongitude;
    public static readonly DateOnly Birth = new(1995, 5, 10);

    public static int AgeOn(DateOnly today) =>
        today.Year - Birth.Year - (today < Birth.AddYears(today.Year - Birth.Year) ? 1 : 0);

    public static ChatUser AsChatUser() => new(Id, FirstName, LastName, Nickname, null);
}

internal sealed record DemoPlace(string Id, string Address, double Latitude, double Longitude);

internal static class DemoPlaces
{
    public static readonly IReadOnlyList<DemoPlace> All =
    [
        new("demo-place-1", "Ada Ciganlija", 44.7877, 20.4096),
        new("demo-place-2", "Tašmajdan", 44.8078, 20.4689),
        new("demo-place-3", "Kalemegdan", 44.8231, 20.4502),
    ];
}

internal sealed record DemoPerson(string Id, string FirstName, string LastName);

internal sealed record DemoSeat(string PlayerId, string FirstName, string LastName, string Status);

internal sealed class DemoGame(Game game)
{
    /// <summary>The game with its open spots counted from the seats.</summary>
    public Game Game =>
        Seats.Count == seated ? game : game with { Needed = game.Needed - (Seats.Count - seated) };

    private int seated;

    public string OrganizerFirstName => game.Organizer[..game.Organizer.IndexOf(' ')];
    public string OrganizerLastName => game.Organizer[(game.Organizer.IndexOf(' ') + 1)..];

    public List<DemoSeat> Seats { get; } = [];
    public bool Deleted { get; set; }

    public DemoGame Seat(IEnumerable<DemoSeat> players)
    {
        Seats.AddRange(players);
        seated = Seats.Count;
        return this;
    }
}

internal sealed class DemoChat
{
    public required ChatRoom Room { get; set; }
    public List<ChatMessage> Messages { get; init; } = [];
}

internal sealed class DemoStore
{
    public readonly object Gate = new();
    public readonly List<DemoPerson> People = [];
    public readonly List<DemoGame> Games = [];
    public readonly List<DemoChat> Chats = [];
    private readonly Dictionary<string, DemoGame> gamesById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DemoPerson> peopleById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DemoPerson> peopleByName = new(StringComparer.Ordinal);

    public AccountData Account { get; set; }

    public DemoStore()
    {
        Account = new AccountData
        {
            Id = DemoAccount.Id,
            Username = SliceData.Nickname,
            Firstname = DemoAccount.FirstName,
            Lastname = DemoAccount.LastName,
            Nickname = DemoAccount.Nickname,
            BirthDate = DemoAccount.Birth.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Gender = "male",
            Phone = SliceData.Phone,
            Latitude = DemoAccount.Latitude,
            Longitude = DemoAccount.Longitude,
            City = "Beograd",
            Sports = [new ProfileSport("football")],
        };

        for (var i = 0; i < Fixtures.Names.Length; i++)
        {
            var (first, last) = Split(Fixtures.Names[i]);
            var person = new DemoPerson(
                (2001 + i).ToString(CultureInfo.InvariantCulture),
                first,
                last
            );
            People.Add(person);
            peopleById[person.Id] = person;
            peopleByName[Fixtures.Names[i]] = person;
        }

        foreach (var source in Fixtures.Games)
        {
            var entry = new DemoGame(Convert(source)).Seat(
                SliceData
                    .PlayerNames(source)
                    .Select(name =>
                    {
                        var player = peopleByName[name];
                        return new DemoSeat(
                            player.Id,
                            player.FirstName,
                            player.LastName,
                            "ACCEPTED"
                        );
                    })
            );
            Games.Add(entry);
            gamesById[entry.Game.Id] = entry;
        }

        foreach (var source in Fixtures.Chats)
        {
            var chatId = $"chat-{source.Id:D2}";
            var messages = SliceData
                .Messages(source)
                .Select(
                    (message, index) =>
                    {
                        var sender = IdOf(message.Author);
                        return new ChatMessage(
                            $"{chatId}-msg-{index + 1:D2}",
                            chatId,
                            sender,
                            message.Text,
                            new DateTimeOffset(message.SentAt),
                            [sender, DemoAccount.Id]
                        );
                    }
                )
                .ToList();
            var ids = new[] { DemoAccount.Id }
                .Concat(source.IsGroup ? messages.Select(m => m.SenderId) : [IdOf(source.Name)])
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            var last = messages[^1];
            Chats.Add(
                new DemoChat
                {
                    Room = new ChatRoom(
                        chatId,
                        ids,
                        last.CreatedAt.AddDays(-20),
                        source.IsGroup ? source.Name : null,
                        Admin: source.IsGroup ? ids[^1] : null
                    )
                    {
                        LastMessageContent = last.Content,
                        LastMessageAt = last.CreatedAt,
                        Users = ids.Select(ChatUserFor).ToArray(),
                    },
                    Messages = messages,
                }
            );
        }
    }

    public DemoGame? FindGame(string id) => gamesById.GetValueOrDefault(id);

    public DemoPerson? FindPerson(string id) => peopleById.GetValueOrDefault(id);

    public ChatUser ChatUserFor(string id)
    {
        if (id == DemoAccount.Id)
            return DemoAccount.AsChatUser();
        var person =
            peopleById.GetValueOrDefault(id)
            ?? throw new KeyNotFoundException("Unknown demo user.");
        return new ChatUser(person.Id, person.FirstName, person.LastName, null, null);
    }

    /// <summary>The shared fixture row a demo game was made from.</summary>
    public static SharedGame Source(Game game) =>
        Fixtures.Games[int.Parse(game.Id.AsSpan(5), CultureInfo.InvariantCulture) - 1];

    public string IdOf(string name) =>
        name == SliceData.Me ? DemoAccount.Id : peopleByName[name].Id;

    private Game Convert(SharedGame source)
    {
        var organizer = peopleByName[SliceData.Organizer(source)];
        var sport = FniSports.All.First(sport => sport.ApiName == source.SportId);
        return new Game(
            $"game-{source.Id:D4}",
            source.Place,
            new DateTimeOffset(
                DateTime.SpecifyKind(source.StartsAt.Date, DateTimeKind.Unspecified),
                TimeSpan.Zero
            ),
            source.StartsAt.ToString("HH:mm", CultureInfo.InvariantCulture),
            source
                .StartsAt.AddMinutes(SliceData.DurationMinutes)
                .ToString("HH:mm", CultureInfo.InvariantCulture),
            sport.Id,
            SliceData.Missing(source),
            source.Capacity,
            (int)SliceData.PerPlayerPrice(source),
            "RSD",
            organizer.FirstName + " " + organizer.LastName,
            source.Description
        )
        {
            OrganizerId = int.Parse(organizer.Id, CultureInfo.InvariantCulture),
            Latitude = source.Latitude,
            Longitude = source.Longitude,
            TotalPrice = SliceData.TotalPrice(source),
            Terrain = SliceData.Terrain(source),
            Venue = SliceData.Venue(source),
        };
    }

    private static (string First, string Last) Split(string name)
    {
        var space = name.IndexOf(' ');
        return (name[..space], name[(space + 1)..]);
    }
}

// What the Home list and the filter/sort sheet ask for, in the app's backend terms.
internal sealed record DemoListingQuery(
    int Sport = 0,
    decimal? MinPrice = null,
    decimal? MaxPrice = null,
    double MaxKm = 100,
    string? PriceOrder = null,
    bool ByDistance = true,
    string TimeOrder = "ASC",
    int Page = 1,
    int Limit = 30
);

internal static class DemoListing
{
    /// <summary>
    /// Rows and order come from Shared SliceStore. The whole result is the first page, so
    /// the list holds all matching games like the other three apps' lists do.
    /// </summary>
    public static List<DemoGame> Select(IEnumerable<DemoGame> games, DemoListingQuery query)
    {
        if (query.Page > 1)
            return [];
        var all = (IReadOnlyList<DemoGame>)games;
        var sort = query.PriceOrder switch
        {
            "ASC" => GameSort.PriceAscending,
            "DESC" => GameSort.PriceDescending,
            _ when query.ByDistance => GameSort.Closest,
            _ when query.TimeOrder == "DESC" => GameSort.Latest,
            _ => GameSort.Earliest,
        };
        return SliceStore
            .Games(
                new GameQuery(
                    SportName(query.Sport),
                    query.MinPrice,
                    query.MaxPrice,
                    query.MaxKm,
                    sort
                )
            )
            .Select(game => all[game.Id - 1])
            .Where(game => !game.Deleted)
            .ToList();
    }

    public static List<DemoGame> Mine(
        IEnumerable<DemoGame> games,
        string userId,
        int sport,
        bool passed,
        int page,
        int limit
    )
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        return games
            .Where(game =>
                !game.Deleted
                && (sport == 0 || game.Game.SportId == sport)
                && game.Seats.Any(seat => seat.PlayerId == userId)
                && IsPassed(game, today) == passed
            )
            .OrderBy(game => DemoStore.Source(game.Game).StartsAt)
            .ThenBy(game => game.Game.Id, StringComparer.Ordinal)
            .Skip((page - 1) * limit)
            .Take(limit)
            .ToList();
    }

    public static bool IsPassed(DemoGame game, DateOnly today) =>
        DateOnly.FromDateTime(game.Game.Date.DateTime) < today;

    public static double DistanceKm(Game game) => SliceStore.DistanceKm(DemoStore.Source(game));

    // The details screen shows "needed minus accepted players", so the accepted ones are added
    // back here: card and details then show the same open spots.
    public static GameDetails Details(DemoGame game) =>
        new(
            game.Game with
            {
                Needed = game.Game.Needed + game.Seats.Count(seat => seat.Status == "ACCEPTED"),
            },
            game.Seats.Select(seat => seat.FirstName + " " + seat.LastName).ToArray()
        )
        {
            Participants = game
                .Seats.Select(seat => new GameParticipant(
                    int.Parse(seat.PlayerId, CultureInfo.InvariantCulture),
                    seat.FirstName,
                    seat.LastName,
                    seat.Status
                ))
                .ToArray(),
        };

    private static string? SportName(int id)
    {
        foreach (var sport in FniSports.All)
        {
            if (sport.Id == id)
                return sport.ApiName;
        }
        return null;
    }
}

internal sealed class DemoGamesApi(DemoStore store) : IGamesApi
{
    public Task<PlayerProfile> ProfileAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(
            new PlayerProfile(
                DemoAccount.Id,
                DemoAccount.FirstName,
                DemoAccount.Latitude,
                DemoAccount.Longitude,
                DemoAccount.AgeOn(DateOnly.FromDateTime(DateTime.Today))
            )
        );
    }

    public Task<IReadOnlyList<Game>> ListAsync(
        PlayerProfile user,
        int sport,
        int page,
        CancellationToken token
    )
    {
        token.ThrowIfCancellationRequested();
        lock (store.Gate)
        {
            var rows = DemoListing.Select(
                store.Games,
                new DemoListingQuery(Sport: sport, Page: page)
            );
            return Task.FromResult<IReadOnlyList<Game>>(rows.Select(row => row.Game).ToArray());
        }
    }

    public Task<IReadOnlyList<Game>> MyGamesAsync(
        PlayerProfile user,
        int sport,
        int page,
        bool passed,
        CancellationToken token
    )
    {
        token.ThrowIfCancellationRequested();
        lock (store.Gate)
        {
            var rows = DemoListing.Mine(store.Games, user.Id, sport, passed, page, 30);
            return Task.FromResult<IReadOnlyList<Game>>(rows.Select(row => row.Game).ToArray());
        }
    }

    public Task<GameDetails> DetailsAsync(string id, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (store.Gate)
        {
            var game = store.FindGame(id);
            return game is null || game.Deleted
                ? Task.FromException<GameDetails>(new KeyNotFoundException("Game not found."))
                : Task.FromResult(DemoListing.Details(game));
        }
    }

    public Task ApplyAsync(string id, string userId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (store.Gate)
        {
            var game = store.FindGame(id);
            if (game is null || game.Deleted)
                return Task.FromException(new KeyNotFoundException("Game not found."));
            if (!game.Seats.Any(seat => seat.PlayerId == userId))
                game.Seats.Add(
                    new DemoSeat(userId, DemoAccount.FirstName, DemoAccount.LastName, "ACCEPTED")
                );
            return Task.CompletedTask;
        }
    }
}
