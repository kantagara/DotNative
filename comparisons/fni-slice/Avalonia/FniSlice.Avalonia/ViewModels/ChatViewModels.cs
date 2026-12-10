using System.Collections.ObjectModel;
using FniSlice.Avalonia.Services;
using FniSlice.Shared;

namespace FniSlice.Avalonia.ViewModels;

/// <summary>Chats tab: the 60 rooms from Shared, filtered by the search box.</summary>
public sealed class ChatsTabViewModel : ObservableObject
{
    private readonly ShellViewModel shell;
    private readonly List<ChatRowViewModel> all;
    private List<ChatRowViewModel> visible;
    private string search = "";

    public ChatsTabViewModel(ShellViewModel shell)
    {
        this.shell = shell;
        all = Fixtures.Chats.Select(c => new ChatRowViewModel(c, shell)).ToList();
        visible = all;
        Add = new Command(() => shell.ShowToast("Creating chats is not part of this demo"));
    }

    public Command Add { get; }

    public IReadOnlyList<ChatRowViewModel> Visible => visible;

    public string SearchText
    {
        get => search;
        set
        {
            if (SetProperty(ref search, value))
                Filter();
        }
    }

    private void Filter()
    {
        var term = search.Trim();
        visible = term.Length == 0
            ? all
            : all.Where(c => c.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase)).ToList();
        OnPropertyChanged(nameof(Visible));
    }
}

public sealed class ChatRowViewModel
{
    private readonly Chat chat;

    public ChatRowViewModel(Chat chat, ShellViewModel shell)
    {
        this.chat = chat;
        Open = new Command(() => shell.Push(new ChatRoomViewModel(shell, chat)));
    }

    public string Name => chat.Name;

    public string Initials => chat.Initials;

    public string LastMessage => chat.LastMessage.Text;

    public string Time => chat.LastMessage.SentAt.ToString("dd.MM HH:mm");

    public Command Open { get; }
}

public sealed class MessageViewModel(string text, bool mine, string initials)
{
    public string Text { get; } = text;

    public string Initials { get; } = initials;

    public bool IsOutgoing { get; } = mine;

    public bool IsIncoming => !mine;
}

/// <summary>One chat room: the message history from Shared and a composer that appends messages.</summary>
public sealed class ChatRoomViewModel : ObservableObject
{
    private string draft = "";

    public ChatRoomViewModel(ShellViewModel shell, Chat chat)
    {
        Name = chat.Name;
        Initials = chat.Initials;
        foreach (var message in SliceData.Messages(chat))
            Messages.Add(new MessageViewModel(message.Text, message.Author == SliceData.Me, Initials));
        Back = new Command(() => shell.Back());
        Send = new Command(SendDraft);
    }

    public string Name { get; }

    public string Initials { get; }

    public ObservableCollection<MessageViewModel> Messages { get; } = new();

    public Command Back { get; }

    public Command Send { get; }

    /// <summary>Raised after a message is appended so the view can scroll to the newest.</summary>
    public event Action? MessageAdded;

    public string Draft
    {
        get => draft;
        set => SetProperty(ref draft, value);
    }

    private void SendDraft()
    {
        var text = draft.Trim();
        if (text.Length == 0)
            return;
        Messages.Add(new MessageViewModel(text, true, Initials));
        Draft = "";
        MessageAdded?.Invoke();
    }
}
