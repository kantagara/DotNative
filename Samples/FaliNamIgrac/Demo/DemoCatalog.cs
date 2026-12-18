namespace FaliNamIgrac;

// Filtering, ordering and paging shared by the Home list (IGamesApi) and the filter/sort
// sheet (CatalogSearchApi over DemoApiClient), so both show the same games in the same order.
internal sealed record DemoListingQuery(
    int Sport = 0,
    decimal? MinPrice = null,
    decimal? MaxPrice = null,
    double MaxKm = 50,
    string? PriceOrder = null,
    bool ByDistance = true,
    string TimeOrder = "ASC",
    int Page = 1,
    int Limit = 30
);

internal static class DemoListing
{
    public static List<DemoGame> Select(IEnumerable<DemoGame> games, DemoListingQuery query)
    {
        var matches = games.Where(game =>
            !game.Deleted
            && (query.Sport == 0 || game.Game.SportId == query.Sport)
            && (query.MinPrice is null || game.Game.Price >= query.MinPrice)
            && (query.MaxPrice is null || game.Game.Price <= query.MaxPrice)
            && DistanceKm(game.Game) <= query.MaxKm
        );
        var ordered = query.PriceOrder switch
        {
            "ASC" => matches.OrderBy(game => game.Game.Price),
            "DESC" => matches.OrderByDescending(game => game.Game.Price),
            _ when query.ByDistance => matches.OrderBy(game => DistanceKm(game.Game)),
            _ when query.TimeOrder == "DESC" => matches
                .OrderByDescending(game => game.Game.Date.DateTime)
                .ThenByDescending(game => game.Game.Start, StringComparer.Ordinal),
            _ => matches
                .OrderBy(game => game.Game.Date.DateTime)
                .ThenBy(game => game.Game.Start, StringComparer.Ordinal),
        };
        return ordered
            .ThenBy(game => game.Game.Id, StringComparer.Ordinal)
            .Skip((query.Page - 1) * query.Limit)
            .Take(query.Limit)
            .ToList();
    }

    // Games the user holds a seat in. Passed games are those dated before today.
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
            .OrderBy(game => game.Game.Date.DateTime)
            .ThenBy(game => game.Game.Start, StringComparer.Ordinal)
            .Skip((page - 1) * limit)
            .Take(limit)
            .ToList();
    }

    public static bool IsPassed(DemoGame game, DateOnly today) =>
        DateOnly.FromDateTime(game.Game.Date.DateTime) < today;

    public static double DistanceKm(Game game) =>
        DistanceKm(DemoAccount.Latitude, DemoAccount.Longitude, game.Latitude, game.Longitude);

    public static double DistanceKm(double lat1, double lon1, double lat2, double lon2)
    {
        const double earthRadiusKm = 6371;
        var dLat = (lat2 - lat1) * Math.PI / 180;
        var dLon = (lon2 - lon1) * Math.PI / 180;
        var sinLat = Math.Sin(dLat / 2);
        var sinLon = Math.Sin(dLon / 2);
        var a =
            sinLat * sinLat
            + Math.Cos(lat1 * Math.PI / 180) * Math.Cos(lat2 * Math.PI / 180) * sinLon * sinLon;
        return 2 * earthRadiusKm * Math.Asin(Math.Sqrt(a));
    }

    public static GameDetails Details(DemoGame game)
    {
        var seats = game
            .Seats.OrderBy(seat =>
                seat.PlayerId
                != game.Game.OrganizerId.ToString(System.Globalization.CultureInfo.InvariantCulture)
            )
            .ToList();
        return new GameDetails(
            game.Game,
            seats.Select(seat => seat.FirstName + " " + seat.LastName).ToArray()
        )
        {
            Participants = seats
                .Select(seat => new GameParticipant(
                    int.Parse(seat.PlayerId, System.Globalization.CultureInfo.InvariantCulture),
                    seat.FirstName,
                    seat.LastName,
                    seat.Status
                ))
                .ToArray(),
        };
    }
}

// Home list, My games and game details without any transport.
internal sealed class DemoGamesApi(DemoStore store) : IGamesApi
{
    public Task<PlayerProfile> ProfileAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var today = DateOnly.FromDateTime(DateTime.Today);
        return Task.FromResult(
            new PlayerProfile(
                DemoAccount.Id,
                DemoAccount.FirstName,
                DemoAccount.Latitude,
                DemoAccount.Longitude,
                DemoAccount.AgeOn(today)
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
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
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
            if (game is null || game.Deleted)
                return Task.FromException<GameDetails>(
                    new InvalidOperationException("Termin nije pronađen.")
                );
            return Task.FromResult(DemoListing.Details(game));
        }
    }

    public Task ApplyAsync(string id, string userId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (store.Gate)
        {
            var game = store.FindGame(id);
            if (game is null || game.Deleted)
                return Task.FromException(new InvalidOperationException("Termin nije pronađen."));
            if (!game.Seats.Any(seat => seat.PlayerId == userId))
                game.Seats.Add(
                    new DemoSeat(userId, DemoAccount.FirstName, DemoAccount.LastName, "PENDING")
                );
            return Task.CompletedTask;
        }
    }
}
