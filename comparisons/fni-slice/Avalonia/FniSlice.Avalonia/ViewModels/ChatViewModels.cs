using System.Collections.ObjectModel;
using FniSlice.Avalonia.Services;
using FniSlice.Shared;

namespace FniSlice.Avalonia.ViewModels;

/// <summary>Chats tab: the rooms from Shared SliceStore, newest message first, filtered by the search box.</summary>
public sealed class ChatsTabViewModel : ObservableObject
{
    private IReadOnlyList<ChatRowViewModel> visible = [];
    private string search = "";

    public ChatsTabViewModel(ShellViewModel shell)
    {
        Shell = shell;
        Add = new Command(() => shell.ShowNotInDemo());
        SliceStore.Changed += Rebuild;
        Rebuild();
    }

    public ShellViewModel Shell { get; }

    public Command Add { get; }

    public IReadOnlyList<ChatRowViewModel> Visible => visible;

    public string Search
    {
        get => search;
        set
        {
            if (SetProperty(ref search, value))
                Rebuild();
        }
    }

    /// <summary>Sign out: this Home is gone.</summary>
    public void Detach() => SliceStore.Changed -= Rebuild;

    private void Rebuild()
    {
        visible = SliceStore
            .Chats(search)
            .Select(chat => new ChatRowViewModel(chat, Shell))
            .ToList();
        OnPropertyChanged(nameof(Visible));
    }
}

public sealed class ChatRowViewModel(Chat chat, ShellViewModel shell)
{
    public string Name => chat.Name;

    public string Initials => chat.Initials.ToUpperInvariant();

    public string LastMessage => chat.LastMessage.Text;

    public string Time => chat.LastMessage.SentAt.ToString("dd.MM HH:mm");

    public Command Open { get; } = new(() => shell.Push(new ChatRoomViewModel(shell, chat)));
}

public sealed class MessageViewModel(ChatMessage message)
{
    public string Text => message.Text;

    public string Initials { get; } = Format.Initials(message.Author);

    public bool Mine { get; } = message.Author == SliceData.Me;

    public bool Theirs => !Mine;
}

/// <summary>One chat room: the message history from Shared and a composer that appends messages.</summary>
public sealed class ChatRoomViewModel : ObservableObject
{
    private readonly Chat chat;
    private string draft = "";

    public ChatRoomViewModel(ShellViewModel shell, Chat chat)
    {
        Shell = shell;
        Name = chat.Name;
        Initials = chat.Initials.ToUpperInvariant();
        this.chat = chat;
        foreach (var message in SliceStore.Messages(chat))
            Messages.Add(new MessageViewModel(message));
        Back = new Command(() => shell.Back());
        Info = new Command(shell.ShowNotInDemo);
        Send = new Command(SendDraft, () => !string.IsNullOrWhiteSpace(draft));
    }

    public ShellViewModel Shell { get; }

    public string Name { get; }

    public string Initials { get; }

    public ObservableCollection<MessageViewModel> Messages { get; } = new();

    public Command Back { get; }

    /// <summary>Group rooms: the icon at the right of the header, in place of the avatar at the left.</summary>
    public Command Info { get; }

    public bool IsGroup => chat.IsGroup;

    public bool IsDirect => !chat.IsGroup;

    public Command Send { get; }

    /// <summary>Raised after a message is appended so the view can scroll to the newest.</summary>
    public event Action? MessageAdded;

    public string Draft
    {
        get => draft;
        set
        {
            if (SetProperty(ref draft, value))
                Send.RaiseCanExecuteChanged();
        }
    }

    private void SendDraft()
    {
        Messages.Add(new MessageViewModel(SliceStore.Send(chat, draft.Trim())));
        Draft = "";
        MessageAdded?.Invoke();
    }
}
