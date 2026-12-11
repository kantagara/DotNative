using System.ComponentModel;
using System.Globalization;
using FniSlice.Shared;
using FniSlice.Uno.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;

namespace FniSlice.Uno.Models;

/// <summary>The real app's texts and formats in the current language.</summary>
public static class L
{
    private static readonly Color White = Color.FromArgb(255, 255, 255, 255);
    private static readonly Color Green = Color.FromArgb(255, 48, 172, 69);

    public static string Get(string key) => Texts.Get(key, App.Lang);

    public static CultureInfo Culture =>
        CultureInfo.GetCultureInfo(
            App.Lang switch
            {
                "en" => "en-GB",
                "ru" => "ru-RU",
                _ => "sr-Latn-RS",
            }
        );

    public static string Clock(DateTime time) =>
        Texts.Format(
            "time_format",
            App.Lang,
            ("hour", time.ToString("HH", CultureInfo.InvariantCulture)),
            ("minute", time.ToString("mm", CultureInfo.InvariantCulture))
        );

    public static string Sport(string sportId) => Get(SliceData.SportTextKey(sportId));

    /// <summary>"Parquet - Indoor", as TerrainVenue() in the real card and details screen.</summary>
    public static string TerrainVenue(Game game) =>
        $"{Get(SliceData.Terrain(game))} - {Get(SliceData.Venue(game))}";

    public static ImageSource Image(string asset) =>
        new BitmapImage(new Uri("ms-appx:///Assets/" + asset));

    public static ImageSource InkTint(string asset) => Art.Tint(asset, App.Ink);

    public static ImageSource WhiteTint(string asset) => Art.Tint(asset, White);

    public static ImageSource GreenTint(string asset) => Art.Tint(asset, Green);
}

/// <summary>One game card. A sign-up changes the missing count, so it raises PropertyChanged.</summary>
public sealed class GameItem(Game game) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public Game Game { get; } = game;

    public bool SignedUp => SliceStore.IsSignedUp(Game);

    /// <summary>Signs the user up and refreshes the card that shows this game.</summary>
    public void SignUp()
    {
        SliceStore.SignUp(Game);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PlayersText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(JoinText)));
    }

    public string Weekday => Game.StartsAt.ToString("dddd", L.Culture).ToUpper(L.Culture);
    public string DateText => Game.StartsAt.ToString("d.MM", L.Culture).ToUpper(L.Culture) + ".";
    public string TimeText => L.Clock(Game.StartsAt);
    public string SportName => L.Sport(Game.SportId);
    public string Place => Game.Place;
    public string PlayersText => $"{Game.Capacity} ({SliceStore.Missing(Game)} {L.Get("missing")})";
    public string DurationText => SliceData.DurationMinutes / 60 + L.Get("hour");
    public string TerrainText => L.TerrainVenue(Game);
    public string TotalPriceText => $"{SliceData.TotalPrice(Game):0.##} RSD";
    public string PerPlayerText => $"{Game.Price} RSD";
    public string JoinText => L.Get(SignedUp ? "details" : "signInAppointment");

    public ImageSource SportIcon => L.Image("sports/" + Fixtures.SportOf(Game).Icon);
    public ImageSource Thumbnail => L.Image(SliceData.Thumbnail(Game));
    public ImageSource ClockInk => L.InkTint("icon/clock.png");
    public ImageSource Location => L.WhiteTint("icon/location.png");
    public ImageSource Players => L.WhiteTint("icon/players.png");
    public ImageSource Field => L.WhiteTint("icon/football_field.png");
    public ImageSource Clock => L.WhiteTint("icon/clock.png");
    public ImageSource PlayersGreen => L.GreenTint("icon/players.png");
    public ImageSource PlayerGreen => L.GreenTint("icon/player.png");
    public ImageSource Arrow => L.WhiteTint("icons/arrow_right.png");
}

/// <summary>One row of the Chats list.</summary>
public sealed class ChatRow(Chat chat)
{
    public Chat Chat { get; } = chat;
    public string Name => Chat.Name;
    public string Initials => SliceData.Initials(Chat.Name);
    public string Last => Chat.LastMessage.Text;
    public string Time =>
        Chat.LastMessage.SentAt.ToString("dd.MM HH:mm", CultureInfo.InvariantCulture);
}

/// <summary>One chat bubble: incoming on the left with the sender's initials, mine on the right.</summary>
public sealed class MessageItem(ChatMessage message)
{
    public string Text => message.Text;
    public bool Mine => message.Author == SliceData.Me;
    public string Initials => SliceData.Initials(message.Author);
    public Visibility IncomingVisibility => Mine ? Visibility.Collapsed : Visibility.Visible;
    public Visibility MineVisibility => Mine ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>One row of the sport menu; a null id is "All sports".</summary>
public sealed class SportChoice(string? id)
{
    public string? Id { get; } = id;
    public string Name => Id is null ? L.Get("allSports") : L.Sport(Id);
    public ImageSource Icon =>
        L.Image(
            Id is null
                ? "icons/all_sports.png"
                : "sports/" + Fixtures.Sports.First(sport => sport.Id == Id).Icon
        );
}
