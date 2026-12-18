using FaliNamIgrac;

sealed class FakeAccount : IAccountService
{
    public static AccountData Data = new()
    {
        Id = "player",
        Firstname = "Player",
        Lastname = "Test",
        Nickname = "tester",
        BirthDate = "2000-01-01",
    };
    public Func<Task<AccountData>> Load = () => Task.FromResult(Data);
    public AccountData? Saved;

    public Task<AccountData> LoadAsync(CancellationToken token) => Load();

    public Task SaveAsync(AccountData account, CancellationToken token)
    {
        Saved = account;
        return Task.CompletedTask;
    }
}

sealed class FakeChat : IChatService
{
    public static ChatRoom Room = new("room", ["player", "other"], DateTimeOffset.UnixEpoch);
    public Func<Task<IReadOnlyList<ChatMessage>>> Messages = () =>
        Task.FromResult<IReadOnlyList<ChatMessage>>([]);
    public Func<ChatMessage, Task<ChatMessage>> Send = message => Task.FromResult(message);
    public readonly System.Threading.Channels.Channel<ChatUpdate> Updates =
        System.Threading.Channels.Channel.CreateUnbounded<ChatUpdate>();

    public IAsyncEnumerable<ChatUpdate> WatchInboxAsync(string userId, CancellationToken token) =>
        WatchAsync("", token);

    public async IAsyncEnumerable<ChatUpdate> WatchAsync(
        string chatId,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token
    )
    {
        yield return new(Connected: true);
        await foreach (var update in Updates.Reader.ReadAllAsync(token))
            yield return update;
    }

    public Func<CancellationToken, Task<IReadOnlyList<ChatRoom>>> Rooms = _ =>
        Task.FromResult<IReadOnlyList<ChatRoom>>([Room]);
    public int ListCalls;

    public Task<IReadOnlyList<ChatRoom>> ListAsync(string userId, CancellationToken token)
    {
        ListCalls++;
        return Rooms(token);
    }

    public Task<IReadOnlyList<ChatMessage>> MessagesAsync(string chatId, CancellationToken token) =>
        Messages();

    public Task MarkReadAsync(string userId, string[] ids, CancellationToken token) =>
        Task.CompletedTask;

    public Task<ChatMessage> SendAsync(ChatMessage message, CancellationToken token) =>
        Send(message);

    public Task<IReadOnlyList<ChatUser>> SearchAsync(string text, CancellationToken token) =>
        Task.FromResult<IReadOnlyList<ChatUser>>([]);

    public Task<ChatRoom> UpdateGroupAsync(
        ChatRoom room,
        string userId,
        string title,
        IReadOnlyList<ChatUser> users,
        CancellationToken token
    ) => Task.FromResult(room with { Title = title, Users = users.ToArray() });

    public Task LeaveGroupAsync(ChatRoom room, string userId, CancellationToken token) =>
        Task.CompletedTask;

    public Task<ChatRoom> CreateGroupAsync(
        string id,
        string userId,
        string title,
        IReadOnlyList<ChatUser> users,
        CancellationToken token
    ) =>
        Task.FromResult(
            Room with
            {
                Id = id,
                Title = title,
                Admin = userId,
                Users = users.ToArray(),
            }
        );

    public Task<ChatRoom> StartAsync(string userId, ChatUser other, CancellationToken token) =>
        Task.FromResult(Room);
}
