using System.Globalization;

namespace FaliNamIgrac;

// Fixed identity of the offline demo account. Only DemoSessionService checks the password.
internal static class DemoAccount
{
    public const string Email = "demo@fni.app";
    public const string Password = "demo1234";
    public const string Id = "1001";
    public const string FirstName = "Demo";
    public const string LastName = "Player";
    public const string Nickname = "demo";
    public const double Latitude = 44.80;
    public const double Longitude = 20.46;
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
        new("demo-place-1", "Ada Ciganlija, teren 3", 44.7877, 20.4096),
        new("demo-place-2", "Tašmajdan, košarkaški teren", 44.8078, 20.4689),
        new("demo-place-3", "Kalemegdan, teniski tereni", 44.8231, 20.4502),
        new("demo-place-4", "Hala Pinki, dvorana 2", 44.8146, 20.4686),
        new("demo-place-5", "SC Vračar, padel centar", 44.7990, 20.4790),
        new("demo-place-6", "Banjica, sportska hala", 44.7800, 20.5100),
        new("demo-place-7", "Novi Beograd, sportski centar", 44.8050, 20.4000),
        new("demo-place-8", "Zvezdara, Tiršova", 44.8050, 20.4900),
    ];
}

internal sealed record DemoPerson(string Id, string FirstName, string LastName);

// Status strings match the backend's acceptance_status values (ACCEPTED, PENDING, REJECTED).
internal sealed record DemoSeat(string PlayerId, string FirstName, string LastName, string Status);

internal sealed class DemoGame
{
    public required Game Game { get; init; }
    public required string OrganizerFirstName { get; init; }
    public required string OrganizerLastName { get; init; }
    public List<DemoSeat> Seats { get; } = [];
    public bool Deleted { get; set; }
}

internal sealed class DemoChat
{
    public required ChatRoom Room { get; set; }
    public List<ChatMessage> Messages { get; init; } = [];
}

// In-memory state shared by every demo fake. All access happens under Gate.
// Data is generated from Random(42), so every run produces identical games, people and chats.
internal sealed class DemoStore
{
    private static readonly int[] Totals = [4, 6, 8, 10, 12, 14, 16, 20];
    private static readonly string[] Terrains = ["parket", "beton", "šljaka", "trava", "sintetika"];
    private static readonly string[] Infos =
    [
        "Donesite svoju opremu.",
        "Dolazak 10 minuta ranije.",
        "Parking ispred hale.",
        "Obavezna sportska obuća.",
        "Početnički nivo dobrodošli.",
    ];
    private static readonly string[] GroupTitles =
    [
        "Subota kad god",
        "Padel ekipa",
        "Ciganlija squad",
        "Teniski klub",
        "Utorak fudbal",
        "Košarka Vračar",
        "Rekreativci BG",
    ];
    private static readonly string[] Sentences =
    [
        "Ćao, ima li mesta za subotu?",
        "Ima, javi se kad stigneš.",
        "Ja sam za 18h.",
        "Pozdrav svima!",
        "Da li neko nosi loptu?",
        "Nosim ja loptu i vodu.",
        "Kasnim 10 minuta.",
        "Super, vidimo se na terenu.",
        "Da li je parking slobodan?",
        "Ima mesta ispred hale.",
        "Hvala na prijavi!",
        "Može li neko da me doda na listu?",
        "Dodao sam te.",
        "Kakav je teren?",
        "Teren je odličan, parket.",
        "Sutra igramo u isto vreme?",
        "Da, isto vreme.",
        "Ko je kapiten?",
        "Ja vodim, javite se.",
        "Vidimo se!",
    ];
    private static readonly string[] FirstNames =
    [
        "Marko",
        "Ana",
        "Nikola",
        "Jelena",
        "Stefan",
        "Milica",
        "Luka",
        "Ivana",
        "Petar",
        "Teodora",
        "Vuk",
        "Sara",
        "Aleksa",
        "Mina",
        "Đorđe",
        "Tijana",
        "Milan",
        "Katarina",
        "Filip",
        "Nina",
        "Bojan",
        "Jovana",
        "Dušan",
        "Lazar",
        "Marija",
        "Uroš",
        "Sofija",
    ];
    private static readonly string[] LastNames =
    [
        "Petrović",
        "Jovanović",
        "Nikolić",
        "Đorđević",
        "Ilić",
        "Marković",
        "Stojanović",
        "Pavlović",
        "Savić",
        "Milosavljević",
        "Kostić",
        "Tomić",
        "Popović",
        "Lazić",
        "Radović",
        "Simić",
        "Vasić",
        "Todorović",
        "Mitić",
        "Ristić",
    ];

    public readonly object Gate = new();
    public readonly List<DemoPerson> People = [];
    public readonly List<DemoGame> Games = [];
    public readonly List<DemoChat> Chats = [];
    private readonly Dictionary<string, DemoGame> gamesById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DemoPerson> peopleById = new(StringComparer.Ordinal);

    // Mutated only under Gate.
    public AccountData Account { get; set; }

    public DemoStore()
    {
        var random = new Random(42);
        var today = DateOnly.FromDateTime(DateTime.Today);
        var now = DateTimeOffset.UtcNow;

        Account = new AccountData
        {
            Id = DemoAccount.Id,
            Username = "demo",
            Firstname = DemoAccount.FirstName,
            Lastname = DemoAccount.LastName,
            Nickname = DemoAccount.Nickname,
            Bio = "Demo nalog za pregled aplikacije.",
            BirthDate = DemoAccount.Birth.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Gender = "male",
            Phone = "+381601234567",
            Latitude = DemoAccount.Latitude,
            Longitude = DemoAccount.Longitude,
            City = "Beograd",
            Address = "Knez Mihailova 1",
            Sports = [new ProfileSport("football")],
            GamesPlayed = 12,
            Rating = 4.6,
        };

        for (var i = 0; i < 120; i++)
        {
            var person = new DemoPerson(
                (2001 + i).ToString(CultureInfo.InvariantCulture),
                FirstNames[random.Next(FirstNames.Length)],
                LastNames[random.Next(LastNames.Length)]
            );
            People.Add(person);
            peopleById[person.Id] = person;
        }

        for (var i = 0; i < 2000; i++)
        {
            var sport = FniSports.All[random.Next(FniSports.All.Count)];
            var place = DemoPlaces.All[random.Next(DemoPlaces.All.Count)];
            var day = today.AddDays(random.Next(1, 31));
            var startHour = random.Next(8, 21);
            var hours = random.Next(1, 3);
            var total = Totals[random.Next(Totals.Length)];
            // Accepted seats include the organizer and stay in [2, total-1], so spots are always open.
            var accepted = random.Next(2, total);
            var perUser = 200 + 50 * random.Next(0, 21);
            var organizer = People[random.Next(People.Count)];
            var member = i % 40 == 7;
            var info = random.Next(10) < 3 ? Infos[random.Next(Infos.Length)] : null;
            var terrain = Terrains[random.Next(Terrains.Length)];
            var venue = random.Next(2) == 0 ? "Zatvoren" : "Otvoren";
            var latitude = place.Latitude + (random.NextDouble() - 0.5) * 0.004;
            var longitude = place.Longitude + (random.NextDouble() - 0.5) * 0.004;

            var game = new Game(
                $"game-{i + 1:D4}",
                place.Address,
                new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(1)),
                $"{startHour:D2}:00",
                $"{startHour + hours:D2}:00",
                sport.Id,
                total - accepted,
                total,
                perUser,
                "RSD",
                organizer.FirstName + " " + organizer.LastName,
                info
            )
            {
                OrganizerId = int.Parse(organizer.Id, CultureInfo.InvariantCulture),
                Latitude = latitude,
                Longitude = longitude,
                TotalPrice = perUser * total,
                Terrain = terrain,
                Venue = venue,
            };
            var entry = new DemoGame
            {
                Game = game,
                OrganizerFirstName = organizer.FirstName,
                OrganizerLastName = organizer.LastName,
            };
            var taken = new HashSet<string>(StringComparer.Ordinal) { organizer.Id };
            entry.Seats.Add(
                new DemoSeat(organizer.Id, organizer.FirstName, organizer.LastName, "ACCEPTED")
            );
            if (member)
            {
                taken.Add(DemoAccount.Id);
                entry.Seats.Add(
                    new DemoSeat(
                        DemoAccount.Id,
                        DemoAccount.FirstName,
                        DemoAccount.LastName,
                        "ACCEPTED"
                    )
                );
            }
            while (entry.Seats.Count(seat => seat.Status == "ACCEPTED") < accepted)
            {
                var player = People[random.Next(People.Count)];
                if (!taken.Add(player.Id))
                    continue;
                entry.Seats.Add(
                    new DemoSeat(player.Id, player.FirstName, player.LastName, "ACCEPTED")
                );
            }
            if (!member && i % 9 == 0)
            {
                var player = People[random.Next(People.Count)];
                if (taken.Add(player.Id))
                    entry.Seats.Add(
                        new DemoSeat(player.Id, player.FirstName, player.LastName, "PENDING")
                    );
            }
            Games.Add(entry);
            gamesById[game.Id] = entry;
        }

        var memberGames = Games.Where((_, index) => index % 40 == 7).ToList();
        for (var c = 0; c < 60; c++)
        {
            var group = c % 3 == 0;
            var chatId = $"chat-{c + 1:D2}";
            var ids = new List<string> { DemoAccount.Id };
            var others = group ? random.Next(3, 7) : 1;
            while (ids.Count - 1 < others)
            {
                var player = People[random.Next(People.Count)];
                if (!ids.Contains(player.Id))
                    ids.Add(player.Id);
            }
            var gameId =
                group && c % 6 == 0 ? memberGames[(c / 6) % memberGames.Count].Game.Id : null;
            var title = group ? GroupTitles[(c / 3) % GroupTitles.Length] : null;
            var created = now.AddDays(-(20 + c));
            var at = now.AddHours(-random.Next(30, 120));
            var messages = new List<ChatMessage>();
            var count = random.Next(10, 31);
            for (var m = 0; m < count; m++)
            {
                at = at.AddMinutes(random.Next(2, 60));
                var sender = ids[random.Next(ids.Count)];
                messages.Add(
                    new ChatMessage(
                        $"{chatId}-msg-{m + 1:D2}",
                        chatId,
                        sender,
                        Sentences[random.Next(Sentences.Length)],
                        at,
                        [sender]
                    )
                );
            }
            var last = messages[^1];
            var room = new ChatRoom(
                chatId,
                ids.ToArray(),
                created,
                title,
                null,
                group ? DemoAccount.Id : null,
                gameId
            )
            {
                LastMessageContent = last.Content,
                LastMessageAt = last.CreatedAt,
                Users = ids.Select(ChatUserFor).ToArray(),
            };
            Chats.Add(new DemoChat { Room = room, Messages = messages });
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
}
