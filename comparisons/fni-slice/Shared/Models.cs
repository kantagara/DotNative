namespace FniSlice.Shared;

public sealed record Sport(string Id, string Icon);

public sealed record Game(
    int Id,
    string Title,
    string SportId,
    string Place,
    double Latitude,
    double Longitude,
    DateTime StartsAt,
    int Players,
    int Capacity,
    decimal Price,
    string Description
);

public sealed record ChatMessage(string Author, string Text, DateTime SentAt);

public sealed record Chat(int Id, string Name, ChatMessage LastMessage)
{
    /// A group has several senders; a direct chat only the other person and the user.
    public bool IsGroup { get; init; }

    public string Initials =>
        string.Concat(
            Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(w => w[0])
        );
}

public sealed record UserProfile(string Name, string Email);
