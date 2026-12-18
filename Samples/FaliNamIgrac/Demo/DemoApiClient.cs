using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace FaliNamIgrac;

// In-process stand-in for the backend transport. It serves only the reads the real
// CatalogSearchApi and the organizer roster use, and it never opens a socket. Every other
// request gets a local error status, so nothing reaches the network.
internal sealed class DemoApiClient(DemoStore store) : IApiClient
{
    public Task<HttpResponseMessage> GetAsync(
        string path,
        CancellationToken token,
        bool authenticated = false,
        TimeSpan? timeout = null
    )
    {
        token.ThrowIfCancellationRequested();
        var (route, query) = Split(path);
        if (route == "game-data/games")
            return Task.FromResult(CatalogPage(query));
        if (route.StartsWith("game-data/user-games/", StringComparison.Ordinal))
            return Task.FromResult(
                MyGamesPage(Uri.UnescapeDataString(route["game-data/user-games/".Length..]), query)
            );
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    public Task<HttpResponseMessage> GetResponseAsync<TQuery>(
        string path,
        TQuery query,
        CancellationToken token,
        bool authenticated = false,
        TimeSpan? timeout = null
    ) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

    public Task<TResponse> GetAsync<TResponse>(
        string path,
        CancellationToken token,
        bool authenticated = false,
        TimeSpan? timeout = null
    )
    {
        token.ThrowIfCancellationRequested();
        var (route, query) = Split(path);
        if (route == "user-data/usersByIds" && typeof(TResponse) == typeof(AccountResponse[]))
        {
            var ids = query
                .Where(pair => pair.Key == "userIds")
                .Select(pair => pair.Value)
                .ToArray();
            AccountResponse[] rows;
            lock (store.Gate)
            {
                rows = ids.Select(id => AccountFor(id))
                    .OfType<AccountData>()
                    .Select(account => new AccountResponse(account))
                    .ToArray();
            }
            return Task.FromResult((TResponse)(object)rows);
        }
        return Task.FromException<TResponse>(
            new NotSupportedException($"Demo mode has no response for {route}.")
        );
    }

    public Task<TResponse> GetAsync<TQuery, TResponse>(
        string path,
        TQuery query,
        CancellationToken token,
        bool authenticated = false,
        TimeSpan? timeout = null
    ) =>
        Task.FromException<TResponse>(
            new NotSupportedException("Demo mode does not serve parameterized reads.")
        );

    // Writes are rejected locally. Demo flows that write use their own in-memory fakes.
    public Task<HttpResponseMessage> PostJsonAsync<T>(
        string path,
        T body,
        CancellationToken token,
        bool authenticated = false,
        TimeSpan? timeout = null
    ) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotImplemented));

    public Task<HttpResponseMessage> PutJsonAsync<T>(
        string path,
        T body,
        CancellationToken token,
        bool authenticated = false,
        TimeSpan? timeout = null
    ) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotImplemented));

    // Caller must hold the lock on store.Gate.
    private AccountData? AccountFor(string id)
    {
        if (id == DemoAccount.Id)
            return store.Account;
        var person = store.FindPerson(id);
        if (person is null)
            return null;
        return new AccountData
        {
            Id = person.Id,
            Username = person.FirstName.ToLowerInvariant(),
            Firstname = person.FirstName,
            Lastname = person.LastName,
            Nickname = person.FirstName.ToLowerInvariant(),
        };
    }

    private HttpResponseMessage CatalogPage(IReadOnlyList<KeyValuePair<string, string>> query)
    {
        var (minPrice, maxPrice, priceOrder, byDistance, timeOrder) = ReadFilters(
            First(query, "filters")
        );
        var listing = new DemoListingQuery(
            Sport: IntParam(query, "sportId", 0),
            MinPrice: minPrice,
            MaxPrice: maxPrice,
            MaxKm: DoubleParam(query, "distance", 50000) / 1000,
            PriceOrder: priceOrder,
            ByDistance: byDistance,
            TimeOrder: timeOrder,
            Page: IntParam(query, "page", 1),
            Limit: IntParam(query, "limit", 30)
        );
        lock (store.Gate)
            return Json(DemoListing.Select(store.Games, listing));
    }

    private HttpResponseMessage MyGamesPage(
        string userId,
        IReadOnlyList<KeyValuePair<string, string>> query
    )
    {
        lock (store.Gate)
            return Json(
                DemoListing.Mine(
                    store.Games,
                    userId,
                    IntParam(query, "sportId", 0),
                    First(query, "appointmentsPassed") == "true",
                    IntParam(query, "page", 1),
                    IntParam(query, "limit", 30)
                )
            );
    }

    // Writes the backend's game-data JSON shape read by CatalogSearchApi (GameResponse).
    private static HttpResponseMessage Json(IReadOnlyList<DemoGame> games)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartArray();
            foreach (var row in games)
                WriteGame(writer, row);
            writer.WriteEndArray();
        }
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(stream.ToArray()),
        };
        response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return response;
    }

    private static void WriteGame(Utf8JsonWriter writer, DemoGame row)
    {
        var game = row.Game;
        writer.WriteStartObject();
        writer.WriteString("appointment_id", game.Id);
        writer.WriteString("appointment_address", game.Address);
        writer.WriteString("appointment_date", game.Date);
        writer.WriteString("start_time", game.Start);
        writer.WriteString("end_time", game.End);
        writer.WriteNumber("sport_id", game.SportId);
        writer.WriteNumber("players_needed", game.Needed);
        writer.WriteNumber("players_total", game.Total);
        writer.WriteNumber("price_per_user", game.Price);
        writer.WriteNumber("price", game.TotalPrice ?? game.Price * game.Total);
        writer.WriteString("currency", game.Currency);
        writer.WriteString("owner_firstname", row.OrganizerFirstName);
        writer.WriteString("owner_lastname", row.OrganizerLastName);
        if (game.Info is not null)
            writer.WriteString("additional_info", game.Info);
        if (game.Terrain is not null)
            writer.WriteString("terrain_type", game.Terrain);
        if (game.Venue is not null)
            writer.WriteString("venue_type", game.Venue);
        writer.WriteNumber("organizer_id", game.OrganizerId);
        writer.WriteNumber("location_lat", game.Latitude);
        writer.WriteNumber("location_lon", game.Longitude);
        writer.WriteEndObject();
    }

    private static (
        decimal? MinPrice,
        decimal? MaxPrice,
        string? PriceOrder,
        bool ByDistance,
        string TimeOrder
    ) ReadFilters(string? filters)
    {
        decimal? min = null;
        decimal? max = null;
        string? priceOrder = null;
        var byDistance = false;
        var timeOrder = "ASC";
        if (string.IsNullOrEmpty(filters))
            return (min, max, priceOrder, byDistance, timeOrder);
        using var document = JsonDocument.Parse(filters);
        var root = document.RootElement;
        if (
            root.TryGetProperty("minPrice", out var minValue)
            && minValue.ValueKind == JsonValueKind.Number
        )
            min = minValue.GetDecimal();
        if (
            root.TryGetProperty("maxPrice", out var maxValue)
            && maxValue.ValueKind == JsonValueKind.Number
        )
            max = maxValue.GetDecimal();
        if (
            root.TryGetProperty("sortByPrice", out var priceValue)
            && priceValue.ValueKind == JsonValueKind.String
        )
            priceOrder = priceValue.GetString();
        if (root.TryGetProperty("sortByDistance", out var distanceValue))
            byDistance = distanceValue.ValueKind == JsonValueKind.True;
        if (
            root.TryGetProperty("sortByTime", out var timeValue)
            && timeValue.ValueKind == JsonValueKind.String
        )
            timeOrder = timeValue.GetString() ?? "ASC";
        return (min, max, priceOrder, byDistance, timeOrder);
    }

    private static (string Route, IReadOnlyList<KeyValuePair<string, string>> Query) Split(
        string path
    )
    {
        var index = path.IndexOf('?', StringComparison.Ordinal);
        var route = index < 0 ? path : path[..index];
        var pairs = new List<KeyValuePair<string, string>>();
        if (index < 0)
            return (route, pairs);
        foreach (var part in path[(index + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = part.IndexOf('=', StringComparison.Ordinal);
            var key = Uri.UnescapeDataString(equals < 0 ? part : part[..equals]);
            var value = equals < 0 ? "" : Uri.UnescapeDataString(part[(equals + 1)..]);
            pairs.Add(new(key, value));
        }
        return (route, pairs);
    }

    private static string? First(IReadOnlyList<KeyValuePair<string, string>> query, string key) =>
        query.FirstOrDefault(pair => pair.Key == key).Value;

    private static int IntParam(
        IReadOnlyList<KeyValuePair<string, string>> query,
        string key,
        int fallback
    ) =>
        int.TryParse(
            First(query, key),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out var value
        )
            ? value
            : fallback;

    private static double DoubleParam(
        IReadOnlyList<KeyValuePair<string, string>> query,
        string key,
        double fallback
    ) =>
        double.TryParse(
            First(query, key),
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out var value
        )
            ? value
            : fallback;
}
