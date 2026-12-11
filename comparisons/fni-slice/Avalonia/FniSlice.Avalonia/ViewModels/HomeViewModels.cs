using System.Globalization;
using Avalonia.Media.Imaging;
using FniSlice.Avalonia.Services;
using FniSlice.Shared;

namespace FniSlice.Avalonia.ViewModels;

/// <summary>Home: the four tabs (Games, My games, Chats, Profile) and the bottom tab bar state.</summary>
public sealed class HomeViewModel : ObservableObject
{
    private int tab;

    public HomeViewModel(ShellViewModel shell)
    {
        Shell = shell;
        Games = new GamesTabViewModel(shell, mine: false);
        MyGames = new GamesTabViewModel(shell, mine: true);
        Chats = new ChatsTabViewModel(shell);
        Profile = new ProfileTabViewModel(shell);
        ShowGames = new Command(() => Tab = 0);
        ShowMyGames = new Command(() => Tab = 1);
        ShowChats = new Command(() => Tab = 2);
        ShowProfile = new Command(() => Tab = 3);
        Plus = new Command(() => shell.ShowNotInDemo());
    }

    public ShellViewModel Shell { get; }

    public GamesTabViewModel Games { get; }

    public GamesTabViewModel MyGames { get; }

    public ChatsTabViewModel Chats { get; }

    public ProfileTabViewModel Profile { get; }

    public Command ShowGames { get; }

    public Command ShowMyGames { get; }

    public Command ShowChats { get; }

    public Command ShowProfile { get; }

    public Command Plus { get; }

    public string ProfileInitial => SliceData.FirstName[..1].ToUpperInvariant();

    public object Content =>
        tab switch
        {
            0 => Games,
            1 => MyGames,
            2 => Chats,
            _ => Profile,
        };

    public int Tab
    {
        get => tab;
        private set
        {
            Games.CloseSheets();
            MyGames.CloseSheets();
            if (SetProperty(ref tab, value))
                OnPropertyChanged(string.Empty);
        }
    }

    /// <summary>The notch and the "+" button show on the two games tabs only.</summary>
    public bool ShowPlus => tab < 2;

    public bool IsChats => tab == 2;

    public double GamesOpacity => tab == 0 ? 1 : 0.2;

    public double MyGamesOpacity => tab == 1 ? 1 : 0.2;

    public double ChatsOpacity => tab == 2 ? 1 : 0.2;

    public double ProfileOpacity => tab == 3 ? 1 : 0.2;

    /// <summary>Called after the language changed in Profile.</summary>
    public void Detach()
    {
        Games.Detach();
        MyGames.Detach();
        Chats.Detach();
    }

    public void Relocalize()
    {
        Games.Relocalize();
        MyGames.Relocalize();
        Profile.Relocalize();
    }
}

/// <summary>One game card. Texts and bitmaps are prepared once; Refresh updates them after a sign-up or a language change.</summary>
public sealed class GameCardViewModel : ObservableObject
{
    private readonly ShellViewModel shell;
    private readonly bool owned;

    public GameCardViewModel(Game game, ShellViewModel shell, bool owned)
    {
        Game = game;
        this.shell = shell;
        this.owned = owned;
        TimeText = Format.Clock(game.StartsAt);
        Thumbnail = AppAssets.Load(SliceData.Thumbnail(game));
        SportIcon = AppAssets.Load("sports/" + Fixtures.SportOf(game).Icon);
        TotalPriceText = Format.Price(SliceData.TotalPrice(game));
        PerPlayerText = Format.Price(SliceData.PerPlayerPrice(game));
        Open = new Command(() => shell.Push(new GameDetailsViewModel(shell, game)));
        Refresh();
    }

    public Game Game { get; }

    public string Weekday { get; private set; } = "";

    public string DateText { get; private set; } = "";

    public string TimeText { get; }

    public Bitmap Thumbnail { get; }

    public Bitmap SportIcon { get; }

    public string SportName { get; private set; } = "";

    public string PlayersText { get; private set; } = "";

    public string DurationText { get; private set; } = "";

    public string FieldText { get; private set; } = "";

    public string TotalPriceText { get; }

    public string PerPlayerText { get; }

    /// <summary>"Sign up" on the games tab, "Details" on My games.</summary>
    public string JoinText { get; private set; } = "";

    public Command Open { get; }

    public void Refresh()
    {
        var culture = Format.Culture;
        Weekday = Game.StartsAt.ToString("dddd", culture).ToUpper(culture);
        DateText = Game.StartsAt.ToString("d.MM", culture).ToUpper(culture) + ".";
        SportName = Format.SportName(Game.SportId);
        PlayersText = Format.Players(Game, SliceStore.Missing(Game));
        DurationText = Format.Duration(SliceData.DurationMinutes);
        FieldText = Format.Field(Game);
        JoinText = Loc.Instance[owned ? "details" : "signInAppointment"];
        OnPropertyChanged(string.Empty);
    }
}

public sealed class SportOption(string? id, Command select)
{
    public string? Id { get; } = id;

    public string Name => Id is null ? Loc.Instance["allSports"] : Format.SportName(Id);

    public Bitmap Photo =>
        AppAssets.Load(
            Id is null
                ? "icons/all_sports.png"
                : "sports/" + Fixtures.Sports.First(s => s.Id == Id).Icon
        );

    public Command Select { get; } = select;
}

public sealed class SortOption(string key, Command select) : ObservableObject
{
    private bool isSelected;

    public string Title => Loc.Instance[key];

    public Command Select { get; } = select;

    public bool IsSelected
    {
        get => isSelected;
        set => SetProperty(ref isSelected, value);
    }

    public void Relocalize() => OnPropertyChanged(nameof(Title));
}

/// <summary>Games tab (all games) and My games tab (games the user signed up for): sport, sort and filter.</summary>
public sealed class GamesTabViewModel : ObservableObject
{
    private static readonly string[] SortKeys =
    [
        "closestLocation",
        "priceUp",
        "priceDown",
        "timeClosest",
        "timeLatest",
    ];

    private readonly ShellViewModel shell;
    private readonly Dictionary<int, GameCardViewModel> cards;
    private IReadOnlyList<GameCardViewModel> visible = [];
    private SportOption sport;
    private int sortIndex;
    private bool sportsOpen;
    private bool sortOpen;
    private bool filterOpen;
    private bool passed;
    private bool invalidDraft;
    private string minPrice = "";
    private string maxPrice = "";
    private string distanceKm = "100";
    private (decimal? Min, decimal? Max, double Distance) applied = (null, null, 100);

    public GamesTabViewModel(ShellViewModel shell, bool mine)
    {
        this.shell = shell;
        Mine = mine;
        // My games holds few cards and builds them when a game is joined.
        cards = mine
            ? []
            : Fixtures.Games.ToDictionary(
                game => game.Id,
                game => new GameCardViewModel(game, shell, false)
            );
        Sports =
        [
            new SportOption(null, new Command(() => ChooseSport(0))),
            .. Fixtures.Sports.Select(
                (s, i) => new SportOption(s.Id, new Command(() => ChooseSport(i + 1)))
            ),
        ];
        sport = Sports[0];
        SortOptions = SortKeys
            .Select((key, i) => new SortOption(key, new Command(() => ChooseSort(i))))
            .ToList();
        SortOptions[0].IsSelected = true;
        ToggleSports = new Command(() => Toggle(ref sportsOpen));
        ToggleSort = new Command(() => Toggle(ref sortOpen));
        ToggleFilter = new Command(() =>
        {
            if (!filterOpen)
                ResetDraft(applied);
            Toggle(ref filterOpen);
        });
        ApplyFilter = new Command(Apply);
        ResetFilter = new Command(() => ResetDraft((null, null, 100)));
        CancelFilter = new Command(CloseSheets);
        ShowUpcoming = new Command(() => Passed = false);
        ShowFinished = new Command(() => Passed = true);
        SliceStore.Changed += Refresh;
        Rebuild();
    }

    public ShellViewModel Shell => shell;

    public bool Mine { get; }

    public bool All => !Mine;

    public string Title => Loc.Instance[Mine ? "myDates" : "availableDates"];

    public IReadOnlyList<SportOption> Sports { get; private set; }

    public IReadOnlyList<SortOption> SortOptions { get; }

    public IReadOnlyList<GameCardViewModel> Visible => visible;

    public bool IsEmpty => visible.Count == 0;

    public bool HasGames => visible.Count > 0;

    public string EmptyText =>
        Loc.Instance[
            !Mine ? "noGames"
            : passed ? "noFinishedGames"
            : "noUpcomingGames"
        ];

    public Command ToggleSports { get; }

    public Command ToggleSort { get; }

    public Command ToggleFilter { get; }

    public Command ApplyFilter { get; }

    public Command ResetFilter { get; }

    public Command CancelFilter { get; }

    public Command ShowUpcoming { get; }

    public Command ShowFinished { get; }

    public string SportName => sport.Name;

    public Bitmap SportPhoto => sport.Photo;

    public bool SportsOpen => sportsOpen;

    /// <summary>My games has no sort or filter: both buttons show one note instead.</summary>
    public bool NoteOpen => Mine && (sortOpen || filterOpen);

    public bool SortOpen => sortOpen && !Mine;

    public bool FilterOpen => filterOpen && !Mine;

    /// <summary>My games: false shows upcoming games, true finished ones.</summary>
    public bool Passed
    {
        get => passed;
        private set
        {
            if (!SetProperty(ref passed, value))
                return;
            OnPropertyChanged(nameof(Upcoming));
            Rebuild();
        }
    }

    public bool Upcoming => !passed;

    public string MinPrice
    {
        get => minPrice;
        set => SetProperty(ref minPrice, value);
    }

    public string MaxPrice
    {
        get => maxPrice;
        set => SetProperty(ref maxPrice, value);
    }

    public string DistanceKm
    {
        get => distanceKm;
        set => SetProperty(ref distanceKm, value);
    }

    public string FilterNote =>
        Loc.Instance[invalidDraft ? "filterInvalidRange" : "filterDistanceHint"];

    public void CloseSheets()
    {
        sportsOpen = sortOpen = filterOpen = false;
        RaiseSheets();
    }

    public void Relocalize()
    {
        Sports = Sports.ToList();
        foreach (var option in SortOptions)
            option.Relocalize();
        foreach (var card in cards.Values)
            card.Refresh();
        OnPropertyChanged(string.Empty);
    }

    /// <summary>Sign out: this Home is gone.</summary>
    public void Detach() => SliceStore.Changed -= Refresh;

    private void Toggle(ref bool sheet)
    {
        var open = !sheet;
        sportsOpen = sortOpen = filterOpen = false;
        sheet = open;
        RaiseSheets();
    }

    private void RaiseSheets()
    {
        OnPropertyChanged(nameof(SportsOpen));
        OnPropertyChanged(nameof(SortOpen));
        OnPropertyChanged(nameof(FilterOpen));
        OnPropertyChanged(nameof(NoteOpen));
    }

    private void ChooseSport(int index)
    {
        sport = Sports[index];
        OnPropertyChanged(string.Empty);
        CloseSheets();
        Rebuild();
    }

    private void ChooseSort(int index)
    {
        sortIndex = index;
        for (var i = 0; i < SortOptions.Count; i++)
            SortOptions[i].IsSelected = i == index;
        CloseSheets();
        Rebuild();
    }

    private void ResetDraft((decimal? Min, decimal? Max, double Distance) values)
    {
        invalidDraft = false;
        MinPrice = values.Min?.ToString(CultureInfo.InvariantCulture) ?? "";
        MaxPrice = values.Max?.ToString(CultureInfo.InvariantCulture) ?? "";
        DistanceKm = values.Distance.ToString(CultureInfo.InvariantCulture);
        OnPropertyChanged(nameof(FilterNote));
    }

    /// <summary>Nonnegative prices, minimum not above maximum, distance 0 to 200 km; otherwise the panel stays open.</summary>
    private void Apply()
    {
        var min = Parse(minPrice, out var minOk);
        var max = Parse(maxPrice, out var maxOk);
        var distance = Parse(distanceKm, out var distanceOk);
        invalidDraft = !minOk || !maxOk || !distanceOk || distance is null or > 200 || min > max;
        OnPropertyChanged(nameof(FilterNote));
        if (invalidDraft)
            return;
        applied = (min, max, (double)distance!.Value);
        CloseSheets();
        Rebuild();
    }

    private static decimal? Parse(string text, out bool ok)
    {
        ok = true;
        if (string.IsNullOrWhiteSpace(text))
            return null;
        ok =
            decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            && value >= 0;
        return value;
    }

    private void Refresh()
    {
        if (Mine)
            Rebuild();
        else
            foreach (var card in cards.Values)
                if (SliceStore.IsSignedUp(card.Game))
                    card.Refresh();
    }

    /// <summary>The rows and their order come from Shared SliceStore; here they only get their cards.</summary>
    private void Rebuild()
    {
        // The fixture games are all in the future, so "Finished" is empty.
        var games =
            !Mine
                ? SliceStore.Games(
                    new GameQuery(
                        sport.Id,
                        applied.Min,
                        applied.Max,
                        applied.Distance,
                        (GameSort)sortIndex
                    )
                )
            : passed ? []
            : SliceStore.MyGames(sport.Id);
        visible = games.Select(Card).ToList();
        OnPropertyChanged(nameof(Visible));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasGames));
        OnPropertyChanged(nameof(EmptyText));
    }

    private GameCardViewModel Card(Game game)
    {
        if (!cards.TryGetValue(game.Id, out var card))
            cards[game.Id] = card = new GameCardViewModel(game, shell, true);
        else if (Mine)
            card.Refresh();
        return card;
    }
}

/// <summary>Game details: summary chip, details card, map, share and sign up.</summary>
public sealed class GameDetailsViewModel : ObservableObject
{
    private readonly ShellViewModel shell;
    private readonly Game game;

    public GameDetailsViewModel(ShellViewModel shell, Game game)
    {
        this.shell = shell;
        this.game = game;
        Shell = shell;
        Back = new Command(() => shell.Back());
        NotInDemo = new Command(shell.ShowNotInDemo);
        SignUp = new Command(() =>
        {
            if (SliceStore.SignUp(game))
                OnPropertyChanged(string.Empty);
        });
    }

    public ShellViewModel Shell { get; }

    public Command Back { get; }

    /// <summary>Share, the organizer chip, Players overview and See on map.</summary>
    public Command NotInDemo { get; }

    public Command SignUp { get; }

    public string BackGlyph => AppServices.IsIos ? "" : "";

    public string SportName => Format.SportName(game.SportId);

    public string LongDate => game.StartsAt.ToString("d. MMMM yyyy", Format.Culture);

    public string TimeRange =>
        $"{Format.Clock(game.StartsAt)} - {Format.Clock(game.StartsAt.AddMinutes(SliceData.DurationMinutes))}";

    public string Organizer => SliceData.Organizer(game);

    public string OrganizerInitials => Format.Initials(Organizer);

    public string Place => game.Place;

    public string TotalPriceText => Format.Price(SliceData.TotalPrice(game));

    public string PerPlayerText =>
        $"{Format.Price(SliceData.PerPlayerPrice(game))} {Loc.Instance["pricePerPlayer"]}";

    /// <summary>Up to four players' initials, then "+N" for the rest; the user is added once signed up.</summary>
    public IReadOnlyList<string> PlayerInitials
    {
        get
        {
            var names = SliceStore.PlayerNames(game);
            var initials = names.Take(4).Select(Format.Initials).ToList();
            if (names.Count > 4)
                initials.Add("+" + (names.Count - 4));
            return initials;
        }
    }

    public bool HasPlayers => PlayerInitials.Count > 0;

    public string FieldType => Format.Field(game);

    public string Comment => game.Description;

    public bool CanSignUp => !SliceStore.IsSignedUp(game);

    public string PlayersText => Format.Players(game, SliceStore.Missing(game));
}
