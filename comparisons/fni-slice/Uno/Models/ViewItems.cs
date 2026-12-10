using System.ComponentModel;
using System.Globalization;
using FniSlice.Shared;
using FniSlice.Uno.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace FniSlice.Uno.Models;

/// <summary>Thumbnail file for each sport, as in the real app's HomeGameCard.Thumbnail().</summary>
public static class SportAssets
{
    public static string Thumbnail(string sportId) =>
        sportId switch
        {
            "football" => "football_one.jpeg",
            "basketball" => "basketball_parquete_one.jpeg",
            "tennis" => "tennis_outdoor_grass_one.jpeg",
            "padel" => "padelOutdoor.jpeg",
            "volleyball" => "volleyball_concrete_one.jpeg",
            "handball" => "handballOutdoorOne.jpeg",
            "badminton" => "badmintonOutdoorOne.jpeg",
            "table_tennis" => "table_tennis.jpeg",
            "running" => "running_1.jpeg",
            "cycling" => "cycling_1.jpeg",
            "swimming" => "swimming_1.jpeg",
            "hiking" => "hiking_1.jpeg",
            _ => "football_one.jpeg",
        };
}

/// <summary>One game row. Players and sign-up change at runtime, so it raises PropertyChanged.</summary>
public sealed class GameItem(Game game) : INotifyPropertyChanged
{
    private int players = game.Players;
    private bool signedUp;

    public event PropertyChangedEventHandler? PropertyChanged;

    public Game Game { get; } = game;
    public string Title => Game.Title;
    public string SportId => Game.SportId;
    public string Place => Game.Place;
    public DateTime StartsAt => Game.StartsAt;
    public int Capacity => Game.Capacity;
    public decimal PricePerPlayer => Game.Price;

    public int Players
    {
        get => players;
        set
        {
            if (players == value)
                return;
            players = value;
            Notify(nameof(Players));
            Notify(nameof(PlayersText));
            Notify(nameof(TotalPriceText));
        }
    }

    public bool SignedUp
    {
        get => signedUp;
        set
        {
            signedUp = value;
            Notify(nameof(SignedUp));
            Notify(nameof(SignUpEnabled));
        }
    }

    public int Missing => Math.Max(0, Capacity - players);
    public bool SignUpEnabled => !signedUp;

    public string Weekday => StartsAt.ToString("dddd", CultureInfo.GetCultureInfo("en-US")).ToUpperInvariant();
    public string DateText => StartsAt.ToString("d.MM.", CultureInfo.InvariantCulture);
    public string TimeText => StartsAt.ToString("HH:mm", CultureInfo.InvariantCulture);
    public string SportName => Strings.SportName(SportId, App.Lang);
    public string DurationText => "1hr";
    public string PlayersText => $"{players} ({Missing} missing)";
    public string TotalPriceText => Game.Price == 0 ? Strings.Get("free", App.Lang) : Strings.Format("price", App.Lang, (int)(Game.Price * Capacity));
    public string PerPlayerText => Game.Price == 0 ? Strings.Get("free", App.Lang) : Strings.Format("price", App.Lang, (int)Game.Price);

    private ImageSource? sportIcon;
    public ImageSource SportIcon => sportIcon ??= new BitmapImage(SportIconUri.For(SportId));

    private ImageBrush? thumbnail;
    public ImageBrush Thumbnail => thumbnail ??= new ImageBrush
    {
        ImageSource = new BitmapImage(new Uri($"ms-appx:///Assets/thumbnails/{SportAssets.Thumbnail(SportId)}")),
        Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill,
    };

    private void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>One row of the Chats list.</summary>
public sealed class ChatRow(Chat chat)
{
    public Chat Chat { get; } = chat;
    public string Name => chat.Name;
    public string Initials => chat.Initials;
    public string Last => chat.LastMessage.Text;
    public string Time => chat.LastMessage.SentAt.ToString("dd.MM HH:mm", CultureInfo.InvariantCulture);
}

/// <summary>One chat bubble. Incoming bubbles are on the left with the sender's initials.</summary>
public sealed class MessageItem(ChatMessage message)
{
    public string Text => message.Text;
    public bool IsIncoming => message.Author != SliceData.Me;
    public string Initials => SliceData.Initials(message.Author);
    public HorizontalAlignment Align => IsIncoming ? HorizontalAlignment.Left : HorizontalAlignment.Right;
    public Visibility AvatarVisibility => IsIncoming ? Visibility.Visible : Visibility.Collapsed;
    public Visibility IncomingVisibility => IsIncoming ? Visibility.Visible : Visibility.Collapsed;
    public Visibility OutgoingVisibility => IsIncoming ? Visibility.Collapsed : Visibility.Visible;
}

public sealed class SportChoice(string? id, string name)
{
    public string? Id { get; } = id;
    public string Name { get; } = name;
    public ImageSource? Icon { get; } = id is null ? null : new BitmapImage(SportIconUri.For(id));
    public bool HasIcon => Icon is not null;
}

public static class SportIconUri
{
    public static Uri For(string sportId) => new($"ms-appx:///Assets/sports/{sportId}.png");
}
