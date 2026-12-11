// The slice's chat backend: rooms, history and send all come from Shared SliceStore, so the
// four apps list, order and extend the rooms identically. Replaces the app's Demo/DemoChats.cs.
using System.Globalization;
using System.Runtime.CompilerServices;
using FniSlice.Shared;
using SharedChat = FniSlice.Shared.Chat;
using SharedMessage = FniSlice.Shared.ChatMessage;

namespace FaliNamIgrac;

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
        IReadOnlyList<ChatRoom> rooms = SliceStore
            .Chats()
            .Select(chat =>
            {
                var last = chat.LastMessage;
                return store.Chats[chat.Id - 1].Room with
                {
                    LastMessageContent = last.Text,
                    LastMessageAt = new DateTimeOffset(last.SentAt),
                };
            })
            .ToArray();
        return Task.FromResult(rooms);
    }

    public Task<IReadOnlyList<ChatMessage>> MessagesAsync(string chatId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var chat = Find(chatId);
        if (chat is null)
            return Task.FromException<IReadOnlyList<ChatMessage>>(
                new KeyNotFoundException("Chat not found.")
            );
        IReadOnlyList<ChatMessage> messages = SliceStore
            .Messages(chat)
            .Select((message, index) => Convert(chatId, index, message))
            .ToArray();
        return Task.FromResult(messages);
    }

    public Task MarkReadAsync(string userId, string[] messageIds, CancellationToken token) =>
        Task.CompletedTask;

    public Task<ChatMessage> SendAsync(ChatMessage message, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var chat = Find(message.ChatId);
        if (chat is null)
            return Task.FromException<ChatMessage>(new KeyNotFoundException("Chat not found."));
        var sent = SliceStore.Send(chat, message.Content);
        return Task.FromResult(message with { CreatedAt = new DateTimeOffset(sent.SentAt) });
    }

    public Task<IReadOnlyList<ChatUser>> SearchAsync(string text, CancellationToken token) =>
        Task.FromResult<IReadOnlyList<ChatUser>>([]);

    public Task<ChatRoom> UpdateGroupAsync(
        ChatRoom room,
        string userId,
        string title,
        IReadOnlyList<ChatUser> users,
        CancellationToken token
    ) => Task.FromException<ChatRoom>(new NotSupportedException());

    public Task LeaveGroupAsync(ChatRoom room, string userId, CancellationToken token) =>
        Task.FromException(new NotSupportedException());

    public Task<ChatRoom> CreateGroupAsync(
        string id,
        string userId,
        string title,
        IReadOnlyList<ChatUser> users,
        CancellationToken token
    ) => Task.FromException<ChatRoom>(new NotSupportedException());

    public Task<ChatRoom> StartAsync(string userId, ChatUser other, CancellationToken token) =>
        Task.FromException<ChatRoom>(new NotSupportedException());

    private static SharedChat? Find(string chatId) =>
        chatId.StartsWith("chat-", StringComparison.Ordinal)
        && int.TryParse(chatId.AsSpan(5), CultureInfo.InvariantCulture, out var id)
        && id >= 1
        && id <= Fixtures.Chats.Count
            ? Fixtures.Chats[id - 1]
            : null;

    private ChatMessage Convert(string chatId, int index, SharedMessage message)
    {
        var sender = store.IdOf(message.Author);
        return new ChatMessage(
            $"{chatId}-msg-{index + 1:D2}",
            chatId,
            sender,
            message.Text,
            new DateTimeOffset(message.SentAt),
            [sender, DemoAccount.Id]
        );
    }
}
