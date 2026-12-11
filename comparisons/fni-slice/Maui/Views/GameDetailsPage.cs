using FniSlice.Maui.Services;
using FniSlice.Shared;

namespace FniSlice.Maui.Views;

/// <summary>Game details (GameDetailsScreen.cs): summary chip over the map image, the details card and Sign up.</summary>
public sealed class GameDetailsPage : ContentPage
{
    private readonly AppState _state;
    private readonly Game _game;
    private readonly Action _changed;
    private readonly ScrollView _scroll = new();

    public GameDetailsPage(AppState state, Game game, Action changed)
    {
        _state = state;
        _game = game;
        _changed = changed;

        var back = Ui.Glyph(DeviceInfo.Platform == DevicePlatform.iOS ? "" : "", 24, 56, 56);
        back.HorizontalOptions = LayoutOptions.Start;
        Ui.OnTap(back, Ui.Pop);
        var share = Ui.Glyph("", 24, 56, 56);
        share.HorizontalOptions = LayoutOptions.End;
        Ui.OnTap(share, () => Ui.NotInDemo(state));

        var page = new Grid { RowDefinitions = { new(56), new(GridLength.Star) } };
        page.Add(back);
        page.Add(share);
        page.Add(_scroll, 0, 1);
        Ui.Root(this, Theme.Background, page);
        Fill();
    }

    private static Label Label(string text, double size = 18, string face = "Medium") =>
        Ui.Text(text, size * Ui.W, face, size == 18 ? Theme.Muted : Theme.Ink);

    private static View Link(string text, Action tap)
    {
        var link = Ui.Text(text, 16 * Ui.W, "ExtraBold", Theme.Primary, TextAlignment.Center);
        link.HeightRequest = 36 * Ui.H;
        return Ui.OnTap(link, tap);
    }

    private static View Item(string icon, string title, params View[] children)
    {
        var header = Ui.Row(
            16 * Ui.W,
            Ui.Img(icon, 16 * Ui.R, 16 * Ui.R, tint: Theme.Ink),
            Label(title, 20)
        );
        header.HorizontalOptions = LayoutOptions.Start;
        var body = new VerticalStackLayout
        {
            Padding = new Thickness(32 * Ui.W, 8 * Ui.H, 0, 16 * Ui.H),
        };
        foreach (var child in children)
            body.Add(child);
        return new VerticalStackLayout { Children = { header, body } };
    }

    private static Border Avatar(string name, double size) =>
        Ui.Avatar(
            name,
            size * Ui.R,
            Theme.Dark ? Color.FromRgb(62, 69, 121) : Color.FromRgb(224, 224, 255),
            size == 50 ? Theme.Muted : Theme.Ink
        );

    private void Fill()
    {
        var (w, h, r) = (Ui.W, Ui.H, Ui.R);
        var lang = _state.Lang;
        var sport = FniFormat.SportName(_game.SportId, lang);
        var organizer = SliceData.Organizer(_game);

        var date = Label(FniFormat.LongDate(_game.StartsAt, lang), 13);
        date.TextColor = Theme.Muted;
        date.Margin = new Thickness(0, 4 * h, 0, 8 * h);
        var time = Label(FniFormat.TimeRange(_game), 13);
        time.TextColor = Theme.Muted;
        time.Margin = new Thickness(0, 0, 0, 4 * h);
        var host = Ui.Row(4 * w, Avatar(organizer, 24), Label(organizer, 13));
        host.HorizontalOptions = LayoutOptions.Start;
        Ui.OnTap(host, () => Ui.NotInDemo(_state));
        var chip = Ui.Box(
            new VerticalStackLayout { Children = { Label(sport, 16, "Bold"), date, time, host } },
            Theme.Dark ? Color.FromRgb(37, 37, 37) : Colors.White,
            12 * r,
            8 * r
        );
        chip.HorizontalOptions = LayoutOptions.Start;
        chip.VerticalOptions = LayoutOptions.End;
        chip.Margin = new Thickness(16 * r, 0, 0, 16 * r);

        var mapWidth = Ui.Width - 32 * r;
        var mapHeight = mapWidth / 1.2;
        var top = new Grid { HeightRequest = mapHeight, Margin = new Thickness(0, 0, 0, 24 * h) };
        top.Add(Ui.Img("images/map.jpg", mapWidth, mapHeight, Aspect.AspectFill, 16 * r));
        top.Add(chip);

        // Up to four overlapping avatars, then "+ N" (GameDetailsScreen.Avatars).
        var names = SliceStore.PlayerNames(_game);
        var avatars = new AbsoluteLayout { HeightRequest = names.Count > 0 ? 50 * r : 0 };
        for (var i = 0; i < Math.Min(4, names.Count); i++)
            Ui.Place(avatars, Avatar(names[i], 50), new Rect(i * 35 * r, 0, 50 * r, 50 * r));
        if (names.Count > 4)
        {
            var more = Avatar("", 50);
            ((Label)more.Content!).Text = "+ " + (names.Count - 4);
            Ui.Place(avatars, more, new Rect(140 * r, 0, 50 * r, 50 * r));
        }
        avatars.Margin = new Thickness(0, 0, 0, 16 * h);

        var address = Label(_game.Place);
        address.Margin = new Thickness(0, 0, 0, 8 * h);
        var perPlayer = Label(
            $"{FniFormat.Money(SliceData.PerPlayerPrice(_game))} {_state.T("pricePerPlayer")}",
            14
        );
        perPlayer.Opacity = .8;
        perPlayer.Margin = new Thickness(0, 4 * h, 0, 0);

        var title = Label(_state.T("details"), 24, "Bold");
        title.Margin = new Thickness(0, 0, 0, 8 * h);
        var signUp = Ui.Box(
            Ui.Row(
                20 * w,
                Ui.Text(_state.T("signInAppointment"), 16 * w, "Medium", Colors.White),
                Ui.Img("icons/arrow_right.png", 24 * w, 24 * h, tint: Colors.White)
            ),
            Theme.Primary,
            16 * r
        );
        signUp.HeightRequest = 56 * h;
        signUp.Margin = new Thickness(0, 24 * h, 0, 0);
        Ui.OnTap(
            signUp,
            () =>
            {
                SliceStore.SignUp(_game);
                Fill();
                _changed();
            }
        );

        var comment = Label(_state.T("comment"), 20);
        comment.Margin = new Thickness(0, 0, 0, 16 * h);
        var description = Label(_game.Description);
        description.Margin = new Thickness(0, 0, 0, 16 * h);
        signUp.IsVisible = !SliceStore.IsSignedUp(_game);

        var card = Ui.Box(
            new VerticalStackLayout
            {
                Children =
                {
                    title,
                    Item(
                        "icon/players.png",
                        _state.T("whoArePlayers"),
                        avatars,
                        Link(_state.T("playersView"), () => Ui.NotInDemo(_state))
                    ),
                    Item("icon/ball.png", _state.T("sportQuestion"), Label(sport)),
                    Item(
                        "icon/map_pin.png",
                        _state.T("where"),
                        address,
                        Link(_state.T("seeOnMap"), () => Ui.NotInDemo(_state))
                    ),
                    Item(
                        "icon/football_field.png",
                        _state.T("fieldType"),
                        Label(FniFormat.TerrainVenue(_game, lang))
                    ),
                    Item(
                        "icon/players.png",
                        _state.T("totalPrice"),
                        Label(FniFormat.Money(SliceData.TotalPrice(_game))),
                        perPlayer
                    ),
                    Item(
                        "icon/players.png",
                        _state.T("numberOfPlayers"),
                        Label(FniFormat.PlayersText(_game, lang))
                    ),
                    comment,
                    description,
                    signUp,
                },
            },
            Theme.Dark ? Color.FromRgb(22, 22, 22) : Color.FromRgb(246, 246, 246),
            16 * r,
            16 * r
        );

        _scroll.Content = new VerticalStackLayout { Padding = 16 * r, Children = { top, card } };
    }
}
