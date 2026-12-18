using System.Runtime.CompilerServices;

namespace FaliNamIgrac;

// In-memory chat backend: 60 rooms, 10 to 30 messages each. Realtime watches stay open and
// deliver nothing, so the app runs with a quiet socket and no network.
internal sealed class DemoChatService(DemoStore store) : IChatService
{
    public async IAsyncEnumerable<ChatUpdate> WatchInboxAsync(
        string userId,
        [EnumeratorCancellation] CancellationToken token
    )
    {
        await Task.Delay(Timeout.Infinite, token);
        yield break;
    }

    public async IAsyncEnumerable<ChatUpdate> WatchAsync(
        string chatId,
        [EnumeratorCancellation] CancellationToken token
    )
    {
        await Task.Delay(Timeout.Infinite, token);
        yield break;
    }

    public Task<IReadOnlyList<ChatRoom>> ListAsync(string userId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (store.Gate)
        {
            IReadOnlyList<ChatRoom> rooms = store
                .Chats.Select(chat => chat.Room)
                .Where(room => room.Participants.Contains(userId))
                .OrderByDescending(room => room.LastMessageAt ?? room.CreatedAt)
                .ToArray();
            return Task.FromResult(rooms);
        }
    }

    public Task<IReadOnlyList<ChatMessage>> MessagesAsync(string chatId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (store.Gate)
        {
            var chat = FindChat(chatId);
            if (chat is null)
                return Task.FromException<IReadOnlyList<ChatMessage>>(
                    new KeyNotFoundException("Chat not found.")
                );
            return Task.FromResult<IReadOnlyList<ChatMessage>>(chat.Messages.ToArray());
        }
    }

    public Task MarkReadAsync(string userId, string[] messageIds, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (store.Gate)
        {
            var ids = messageIds.ToHashSet(StringComparer.Ordinal);
            foreach (var chat in store.Chats)
                for (var i = 0; i < chat.Messages.Count; i++)
                {
                    var message = chat.Messages[i];
                    if (!ids.Contains(message.Id) || message.SeenBy.Contains(userId))
                        continue;
                    chat.Messages[i] = message with { SeenBy = [.. message.SeenBy, userId] };
                }
        }
        return Task.CompletedTask;
    }

    public Task<ChatMessage> SendAsync(ChatMessage message, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (store.Gate)
        {
            var chat = FindChat(message.ChatId);
            if (chat is null)
                return Task.FromException<ChatMessage>(new KeyNotFoundException("Chat not found."));
            chat.Messages.Add(message);
            chat.Room = WithLastMessage(chat.Room, message);
            return Task.FromResult(message);
        }
    }

    public Task<IReadOnlyList<ChatUser>> SearchAsync(string text, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var term = text.Trim();
        if (term.Length == 0)
            return Task.FromResult<IReadOnlyList<ChatUser>>([]);
        lock (store.Gate)
        {
            IReadOnlyList<ChatUser> users = store
                .People.Where(person =>
                    (person.FirstName + " " + person.LastName).Contains(
                        term,
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                .Take(20)
                .Select(person => store.ChatUserFor(person.Id))
                .ToArray();
            return Task.FromResult(users);
        }
    }

    public Task<ChatRoom> UpdateGroupAsync(
        ChatRoom room,
        string userId,
        string title,
        IReadOnlyList<ChatUser> users,
        CancellationToken token
    )
    {
        token.ThrowIfCancellationRequested();
        lock (store.Gate)
        {
            var chat = FindChat(room.Id);
            if (chat is null)
                return Task.FromException<ChatRoom>(new KeyNotFoundException("Chat not found."));
            var updated = Rebuild(
                chat.Room.Id,
                Members(userId, users),
                chat.Room.CreatedAt,
                title,
                chat.Room.Admin,
                chat.Room.GameId
            );
            chat.Room = WithLastMessage(updated, chat.Room);
            return Task.FromResult(chat.Room);
        }
    }

    public Task LeaveGroupAsync(ChatRoom room, string userId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (store.Gate)
        {
            var chat = FindChat(room.Id);
            if (chat is null)
                return Task.FromException(new KeyNotFoundException("Chat not found."));
            var remaining = chat.Room.Participants.Where(id => id != userId).ToArray();
            chat.Room = WithLastMessage(
                Rebuild(
                    chat.Room.Id,
                    remaining,
                    chat.Room.CreatedAt,
                    chat.Room.Title,
                    chat.Room.Admin,
                    chat.Room.GameId
                ),
                chat.Room
            );
            return Task.CompletedTask;
        }
    }

    public Task<ChatRoom> CreateGroupAsync(
        string id,
        string userId,
        string title,
        IReadOnlyList<ChatUser> users,
        CancellationToken token
    )
    {
        token.ThrowIfCancellationRequested();
        lock (store.Gate)
        {
            var roomId = string.IsNullOrWhiteSpace(id)
                ? $"chat-new-{store.Chats.Count + 1:D2}"
                : id;
            var room = Rebuild(
                roomId,
                Members(userId, users),
                DateTimeOffset.UtcNow,
                title,
                userId,
                null
            );
            store.Chats.Add(new DemoChat { Room = room });
            return Task.FromResult(room);
        }
    }

    public Task<ChatRoom> StartAsync(string userId, ChatUser other, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (store.Gate)
        {
            var existing = store.Chats.FirstOrDefault(chat =>
                chat.Room.Title is null
                && chat.Room.Participants.Length == 2
                && chat.Room.Participants.Contains(userId)
                && chat.Room.Participants.Contains(other.Id)
            );
            if (existing is not null)
                return Task.FromResult(existing.Room);
            var room = Rebuild(
                $"chat-new-{store.Chats.Count + 1:D2}",
                [userId, other.Id],
                DateTimeOffset.UtcNow,
                null,
                null,
                null
            );
            store.Chats.Add(new DemoChat { Room = room });
            return Task.FromResult(room);
        }
    }

    // Caller must hold store.Gate.
    private DemoChat? FindChat(string id) => store.Chats.FirstOrDefault(chat => chat.Room.Id == id);

    private string[] Members(string userId, IReadOnlyList<ChatUser> users) =>
        new[] { userId }
            .Concat(users.Select(user => user.Id))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    // Caller must hold store.Gate. Users are resolved from the demo people list.
    private ChatRoom Rebuild(
        string id,
        string[] participants,
        DateTimeOffset createdAt,
        string? title,
        string? admin,
        string? gameId
    ) =>
        new(id, participants, createdAt, title, null, admin, gameId)
        {
            Users = participants.Select(store.ChatUserFor).ToArray(),
        };

    private static ChatRoom WithLastMessage(ChatRoom room, ChatMessage message) =>
        new(
            room.Id,
            room.Participants,
            room.CreatedAt,
            room.Title,
            room.ImageUrl,
            room.Admin,
            room.GameId
        )
        {
            LastMessageContent = message.Content,
            LastMessageAt = message.CreatedAt,
            Users = room.Users,
        };

    private static ChatRoom WithLastMessage(ChatRoom room, ChatRoom source) =>
        new(
            room.Id,
            room.Participants,
            room.CreatedAt,
            room.Title,
            room.ImageUrl,
            room.Admin,
            room.GameId
        )
        {
            LastMessageContent = source.LastMessageContent,
            LastMessageAt = source.LastMessageAt,
            Users = room.Users,
        };
}
