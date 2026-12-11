using System.Globalization;
using FniSlice.Maui.Services;
using FniSlice.Shared;
#if IOS
using CoreGraphics;
using UIKit;
#endif

namespace FniSlice.Maui.Views;

/// <summary>
/// The games list on Home (HomeScreen.cs, HomeFilters.cs, HomeMyGames.cs). The same view serves
/// "Available games" (all fixtures) and "My games" (the games the user signed up for).
/// </summary>
public sealed class GamesView : Grid
{
    private static readonly string[] SortKeys =
    {
        "closestLocation",
        "priceUp",
        "priceDown",
        "timeClosest",
        "timeLatest",
    };

    private readonly AppState _state;
    private readonly bool _mine;
    private readonly CollectionView _list;
    private readonly Label _empty;
    private readonly ContentView _sportButton = new();
    private readonly ContentView _sheet = new();
    private readonly List<GameCard> _cards = new();
    private View? _periods;
    private string _open = "";
    private string _sport = "";
    private int _sort;
    private bool _finished;
    private (string Min, string Max, string Distance) _filter = ("", "", "100");

    public GamesView(AppState state, bool mine)
    {
        _state = state;
        _mine = mine;
        var (w, h, r) = (Ui.W, Ui.H, Ui.R);
        Padding = new Thickness(16 * w, mine ? 8 * h : 0, 16 * w, 0);
        RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        RowDefinitions.Add(new RowDefinition(GridLength.Star));

        var title = Ui.Text(
            state.T(mine ? "myDates" : "availableDates"),
            32 * r,
            "Bold",
            align: TextAlignment.Center
        );
        title.Margin = new Thickness(0, 0, 0, 32 * h);
        var top = new VerticalStackLayout { Children = { title } };
        if (mine)
        {
            top.Add(_periods = new ContentView { Margin = new Thickness(0, 0, 0, 24 * h) });
            DrawPeriods();
        }

        var toolbar = new Grid
        {
            ColumnDefinitions = { new(GridLength.Star), new(56 * r), new(56 * r) },
            ColumnSpacing = 8 * w,
            HeightRequest = 56 * h,
        };
        toolbar.Add(Ui.OnTap(_sportButton, () => Toggle("sports")));
        toolbar.Add(Square("icon/sort.png", () => Toggle("sort")), 1);
        toolbar.Add(Square("icon/filter.png", () => Toggle("filter")), 2);
        DrawSportButton();
        top.Add(toolbar);
        top.Add(_sheet);
        top.Add(Ui.Gap(24 * h));
        this.Add(top);

        _empty = Ui.Text("", 16 * r, align: TextAlignment.Center);
        _empty.VerticalOptions = LayoutOptions.Start;
        this.Add(_empty, 0, 1);

        _list = new CollectionView
        {
            SelectionMode = SelectionMode.None,
            ItemSizingStrategy = ItemSizingStrategy.MeasureAllItems,
            ItemTemplate = new DataTemplate(() =>
            {
                var card = new GameCard(this, state, mine);
                _cards.Add(card);
                return card;
            }),
        };
        this.Add(_list, 0, 1);
        if (!mine)
            Refresh();
    }

    /// <summary>Rebuilds the list from the current sport, order and filter.</summary>
    public void Refresh()
    {
        var sport = _sport.Length > 0 ? _sport : null;
        var items = _mine
            ? _finished
                ? []
                : SliceStore.MyGames(sport)
            : SliceStore.Games(
                new GameQuery(
                    sport,
                    Number(_filter.Min),
                    Number(_filter.Max),
                    (double)(Number(_filter.Distance) ?? 100),
                    (GameSort)_sort
                )
            );
        _list.ItemsSource = items;
        _empty.Text =
            items.Count > 0
                ? ""
                : _state.T(
                    !_mine ? "noGames"
                    : _finished ? "noFinishedGames"
                    : "noUpcomingGames"
                );
    }

    /// <summary>A sign-up changes the cards that are on screen without resetting the list.</summary>
    public void SignedUpChanged()
    {
        foreach (var card in _cards)
            card.Fill();
    }

    public void Open(Game game) =>
        _ = Ui.Push(new GameDetailsPage(_state, game, _mine ? Refresh : SignedUpChanged));

    private void Toggle(string sheet)
    {
        _open = _open == sheet ? "" : sheet;
        _sheet.Content = _open switch
        {
            "sports" => SportMenu(),
            "sort" when _mine => Note(_state.T("filterMyGamesLimit")),
            "filter" when _mine => Note(_state.T("filterMyGamesLimit")),
            "sort" => SortMenu(),
            "filter" => FilterMenu(_filter, false),
            _ => null,
        };
    }

    /// <summary>Upcoming / Finished switch on My games (MyPeriod).</summary>
    private void DrawPeriods()
    {
        var r = Ui.R;
        View Period(string key, bool finished)
        {
            var selected = _finished == finished;
            var button = Ui.Box(
                Ui.Text(
                    _state.T(key),
                    16 * r,
                    "Medium",
                    selected ? Colors.White : Theme.Ink,
                    TextAlignment.Center
                ),
                !selected ? Colors.Transparent
                    : Theme.Dark ? Color.FromRgb(128, 128, 128)
                    : Colors.Black,
                100 * r
            );
            button.HeightRequest = 48 * r;
            return Ui.OnTap(
                button,
                () =>
                {
                    _finished = finished;
                    DrawPeriods();
                    Refresh();
                }
            );
        }
        var row = new Grid { ColumnDefinitions = { new(), new() } };
        row.Add(Period("upcoming", false));
        row.Add(Period("finished", true), 1);
        ((ContentView)_periods!).Content = Ui.Box(row, Theme.Card(false), 100 * r, 2 * r);
    }

    private void DrawSportButton()
    {
        var (w, r) = (Ui.W, Ui.R);
        var icon =
            _sport.Length == 0
                ? Ui.Img("icons/all_sports.png", 20 * r, 20 * r)
                : Ui.Img(FniFormat.SportImage(_sport), 20 * r, 20 * r, Aspect.AspectFill, 10 * r);
        var row = new Grid
        {
            ColumnDefinitions =
            {
                new(GridLength.Auto),
                new(GridLength.Star),
                new(GridLength.Auto),
            },
            ColumnSpacing = 12 * w,
        };
        row.Add(icon);
        row.Add(
            Ui.Text(
                _sport.Length == 0
                    ? _state.T("allSports")
                    : FniFormat.SportName(_sport, _state.Lang),
                16 * r
            ),
            1
        );
        row.Add(Ui.Img("icons/arrow_down.png", 16 * r, 16 * r, tint: Theme.Ink), 2);
        var box = Ui.Box(row, Theme.Card(false), 14 * r, new Thickness(14 * w, 0));
        box.HeightRequest = 56 * r;
        _sportButton.Content = box;
    }

    private static View Square(string asset, Action tap)
    {
        var size = 56 * Ui.R;
        var box = Ui.Box(
            Ui.Img(asset, size * 0.42, size * 0.42, tint: Theme.Ink),
            Theme.Card(false),
            14 * Ui.R
        );
        box.WidthRequest = box.HeightRequest = size;
        box.VerticalOptions = LayoutOptions.Center;
        return Ui.OnTap(box, tap);
    }

    private View SportMenu()
    {
        var (w, r) = (Ui.W, Ui.R);
        var rows = new VerticalStackLayout();
        foreach (var id in Fixtures.Sports.Select(s => s.Id).Prepend(""))
        {
            var icon =
                id.Length == 0
                    ? Ui.Img("icons/all_sports.png", 20 * r, 20 * r)
                    : Ui.Img(FniFormat.SportImage(id), 20 * r, 20 * r, Aspect.AspectFill, 10 * r);
            var row = new Grid
            {
                ColumnDefinitions = { new(GridLength.Auto), new(GridLength.Star) },
                ColumnSpacing = 16 * w,
                HeightRequest = 44 * r,
                Padding = new Thickness(14 * w, 0),
                BackgroundColor = Colors.Transparent,
            };
            row.Add(icon);
            row.Add(
                Ui.Text(
                    id.Length == 0 ? _state.T("allSports") : FniFormat.SportName(id, _state.Lang),
                    16 * r
                ),
                1
            );
            rows.Add(
                Ui.OnTap(
                    row,
                    () =>
                    {
                        _sport = id;
                        DrawSportButton();
                        Toggle("sports");
                        Refresh();
                    }
                )
            );
        }
        var menu = Ui.Box(new ScrollView { Content = rows }, Theme.Card(false), 14 * r);
        menu.HeightRequest = 260 * r;
        return menu;
    }

    private View SortMenu()
    {
        var r = Ui.R;
        var rows = new VerticalStackLayout();
        for (var i = 0; i < SortKeys.Length; i++)
        {
            var index = i;
            var label = Ui.Text(
                _state.T(SortKeys[i]),
                16 * r,
                i == _sort ? "Bold" : "Regular",
                i == _sort ? Theme.Primary : Theme.Ink
            );
            label.HeightRequest = 40 * r;
            rows.Add(
                Ui.OnTap(
                    label,
                    () =>
                    {
                        _sort = index;
                        Toggle("sort");
                        Refresh();
                    }
                )
            );
        }
        return Ui.Box(rows, Theme.Card(false), 14 * r, new Thickness(14 * Ui.W, 12 * r));
    }

    /// <summary>Price and distance fields with Apply, Reset and Cancel. Apply keeps the panel open while the values are invalid.</summary>
    private View FilterMenu((string Min, string Max, string Distance) draft, bool invalid)
    {
        var r = Ui.R;
        Entry Input(string key, string value, VerticalStackLayout rows)
        {
            var entry = new Entry
            {
                Text = value,
                FontFamily = "Regular",
                FontSize = 16 * r,
                TextColor = Theme.Ink,
                HeightRequest = 44 * r,
                BackgroundColor = Colors.Transparent,
            };
            rows.Add(
                new VerticalStackLayout
                {
                    Spacing = 4 * r,
                    Children = { Note(_state.T(key)), entry },
                }
            );
            return entry;
        }

        var rows = new VerticalStackLayout
        {
            Spacing = 8 * r,
            Padding = new Thickness(14 * Ui.W, 12 * r),
        };
        rows.Add(Ui.Text(_state.T("filter"), 16 * r, "Bold"));
        var min = Input("filterMinPrice", draft.Min, rows);
        var max = Input("filterMaxPrice", draft.Max, rows);
        var distance = Input("filterDistanceKm", draft.Distance, rows);
        rows.Add(Note(_state.T(invalid ? "filterInvalidRange" : "filterDistanceHint")));

        Label Action(string key, Action tap)
        {
            return Ui.OnTap(Ui.Text(_state.T(key), 17 * r), tap);
        }
        rows.Add(
            new HorizontalStackLayout
            {
                Spacing = 8 * r,
                Children =
                {
                    Action(
                        "filterApply",
                        () =>
                        {
                            var next = (min.Text ?? "", max.Text ?? "", distance.Text ?? "");
                            if (!Valid(next))
                            {
                                _sheet.Content = FilterMenu(next, true);
                                return;
                            }
                            _filter = next;
                            Toggle("filter");
                            Refresh();
                        }
                    ),
                    Action(
                        "filterReset",
                        () => _sheet.Content = FilterMenu(("", "", "100"), false)
                    ),
                    Action("filterCancel", () => Toggle("filter")),
                },
            }
        );
        var menu = Ui.Box(new ScrollView { Content = rows }, Theme.Card(false), 14 * r);
        menu.HeightRequest = 340 * r;
        return menu;
    }

    private static Label Note(string text) => Ui.Text(text, 14 * Ui.R);

    private static decimal? Number(string text) =>
        decimal.TryParse(
            text.Trim().Replace(',', '.'),
            NumberStyles.Number,
            CultureInfo.InvariantCulture,
            out var value
        )
            ? value
            : null;

    private static bool Valid((string Min, string Max, string Distance) draft)
    {
        var (min, max, distance) = (Number(draft.Min), Number(draft.Max), Number(draft.Distance));
        return (draft.Min.Trim().Length == 0 || min >= 0)
            && (draft.Max.Trim().Length == 0 || max >= 0)
            && (min is null || max is null || min <= max)
            && distance is >= 0 and <= 200;
    }

    /// <summary>Scroll benchmark: scrolls the native list for 10 s and prints FNI_SCROLL (iOS only).</summary>
    public void StartBenchmark()
    {
        Dispatcher.DispatchDelayed(
            TimeSpan.FromSeconds(1.5),
            () =>
            {
#if IOS
                // MAUI 10's CollectionView handler wraps the UICollectionView in a container view.
                if (FindCollectionView(_list.Handler?.PlatformView as UIView) is { } view)
                {
                    var max = Math.Max(0, view.ContentSize.Height - view.Bounds.Height);
                    ScrollBench.Run(y => view.SetContentOffset(new CGPoint(0, y), false), max);
                }
                else
                    Console.WriteLine("FNI_SCROLL error=no UICollectionView");
#endif
            }
        );
    }

#if IOS
    private static UICollectionView? FindCollectionView(UIView? root)
    {
        if (root is null)
            return null;
        if (root is UICollectionView found)
            return found;
        foreach (var child in root.Subviews)
            if (FindCollectionView(child) is { } nested)
                return nested;
        return null;
    }
#endif
}

/// <summary>One game card (HomeGameCard.cs). The list recycles it; Fill writes the bound game into it.</summary>
public sealed class GameCard : ContentView
{
    private static readonly Color Green = Color.FromRgb(48, 172, 69);

    private readonly AppState _state;
    private readonly Label _weekday,
        _date,
        _time,
        _sport,
        _place,
        _players,
        _field,
        _total,
        _price;
    private readonly Image _thumbnail,
        _sportIcon;
    private string _shownSport = "";

    public GameCard(GamesView owner, AppState state, bool mine)
    {
        _state = state;
        var (w, r) = (Ui.W, Ui.R);
        Padding = new Thickness(0, 0, 0, 24 * Ui.H);

        Label Centered(double size, string face) =>
            Ui.Text("", size * r, face, align: TextAlignment.Center);
        _thumbnail = new Image
        {
            Aspect = Aspect.AspectFill,
            WidthRequest = 72 * r,
            HeightRequest = 83 * r,
            HorizontalOptions = LayoutOptions.Center,
        };
        _thumbnail.Clip = new Microsoft.Maui.Controls.Shapes.RoundRectangleGeometry(
            8 * r,
            new Rect(0, 0, 72 * r, 83 * r)
        );
        var date = new VerticalStackLayout
        {
            Spacing = 4 * r,
            WidthRequest = 80 * r,
            Children =
            {
                Ui.Img("icon/clock.png", 12 * r, 12 * r, tint: Theme.Ink),
                (_weekday = Centered(14, "Medium")),
                (_date = Centered(24, "Bold")),
                (_time = Centered(24, "Bold")),
                Ui.Gap(16 * r),
                _thumbnail,
            },
        };

        _sportIcon = new Image
        {
            Aspect = Aspect.AspectFit,
            WidthRequest = 24 * r,
            HeightRequest = 24 * r,
        };
        var duration = Detail(Ui.Img("icon/clock.png", 15 * r, 15 * r, tint: Colors.White));
        duration.Text = FniFormat.Duration(state.Lang);

        var price = Ui.Box(
            Ui.Row(
                4 * r,
                Ui.Img("icon/players.png", 16 * r, 16 * r, tint: Green),
                (_total = Ui.Text("", 14 * r, "Medium", Green)),
                Ui.Gap(3 * r),
                Ui.Img("icon/player.png", 16 * r, 16 * r, tint: Green),
                (_price = Ui.Text("", 14 * r, "Medium", Green))
            ),
            Color.FromRgb(210, 244, 206),
            16 * r,
            new Thickness(0, 4 * r)
        );
        price.HeightRequest = 32 * r;

        var info = new VerticalStackLayout { Spacing = 8 * r };
        info.Add((_sport = Detail(_sportIcon)).Parent as View);
        info.Add(
            (
                _place = Detail(Ui.Img("icon/location.png", 15 * r, 15 * r, tint: Colors.White))
            ).Parent as View
        );
        info.Add(
            (
                _players = Detail(Ui.Img("icon/players.png", 15 * r, 15 * r, tint: Colors.White))
            ).Parent as View
        );
        info.Add(duration.Parent as View);
        info.Add(
            (
                _field = Detail(
                    Ui.Img("icon/football_field.png", 15 * r, 15 * r, tint: Colors.White)
                )
            ).Parent as View
        );
        info.Add(price);

        var join = Ui.Box(
            Ui.Row(
                20 * r,
                Ui.Text(
                    state.T(mine ? "details" : "signInAppointment"),
                    16 * r,
                    "Medium",
                    Colors.White
                ),
                Ui.Img("icons/arrow_right.png", 24 * r, 24 * r, tint: Colors.White)
            ),
            Theme.Dark ? Color.FromRgb(37, 37, 37) : Colors.Black,
            18 * r
        );
        join.HeightRequest = 36 * r;
        Ui.OnTap(
            join,
            () =>
            {
                if (BindingContext is Game game)
                    owner.Open(game);
            }
        );

        var details = new VerticalStackLayout
        {
            Spacing = 8 * r,
            Children =
            {
                Ui.Box(info, Theme.Dark ? Theme.Secondary : Theme.Surface, 16 * r, 16 * r),
                join,
            },
        };
        var row = new Grid
        {
            ColumnDefinitions = { new(80 * r), new(GridLength.Star) },
            ColumnSpacing = 10 * w,
        };
        row.Add(date);
        row.Add(details, 1);
        Content = Ui.OnTap(
            Ui.Box(row, Theme.Dark ? Theme.Background : Colors.White, 24 * r, 16 * r),
            () =>
            {
                if (BindingContext is Game game)
                    owner.Open(game);
            }
        );
    }

    /// <summary>Icon in a 24 pt box (a black disc on the light theme) and a wrapping text; returns the text.</summary>
    private static Label Detail(Image icon)
    {
        var r = Ui.R;
        var mark = Ui.Box(icon, Theme.Dark ? Colors.Transparent : Colors.Black, 12 * r);
        mark.WidthRequest = mark.HeightRequest = 24 * r;
        mark.VerticalOptions = LayoutOptions.Center;
        var label = Ui.Text("", 14 * r, "Medium");
        label.LineBreakMode = LineBreakMode.WordWrap;
        var row = new Grid
        {
            ColumnDefinitions = { new(24 * r), new(GridLength.Star) },
            ColumnSpacing = 4 * r,
        };
        row.Add(mark);
        row.Add(label, 1);
        return label;
    }

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();
        Fill();
    }

    public void Fill()
    {
        if (BindingContext is not Game game)
            return;
        var lang = _state.Lang;
        _weekday.Text = FniFormat.Weekday(game, lang);
        _date.Text = FniFormat.ShortDate(game.StartsAt);
        _time.Text = FniFormat.Time(game.StartsAt);
        _sport.Text = FniFormat.SportName(game.SportId, lang);
        _place.Text = game.Place;
        _players.Text = FniFormat.PlayersText(game, lang);
        _field.Text = FniFormat.TerrainVenue(game, lang);
        _total.Text = FniFormat.Money(SliceData.TotalPrice(game));
        _price.Text = FniFormat.Money(SliceData.PerPlayerPrice(game));
        if (_shownSport == game.SportId)
            return;
        _shownSport = game.SportId;
        _thumbnail.Source = Ui.Source(SliceData.Thumbnail(game));
        _sportIcon.Source = Ui.Source(FniFormat.SportImage(game.SportId));
    }
}
