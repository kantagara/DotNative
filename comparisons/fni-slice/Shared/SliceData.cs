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
            var author = (chat.Id + i) % 3 == 0 ? Me : chat.Name;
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
