using System.Globalization;
using Avalonia.Media.Imaging;
using FniSlice.Avalonia.Services;
using FniSlice.Shared;

namespace FniSlice.Avalonia.ViewModels;

/// <summary>Home: the four tabs (Games, My games, Chats, Profile) and the bottom tab bar state.</summary>
public sealed class HomeViewModel : ObservableObject
{
    private readonly ShellViewModel shell;
    private int tab;

    public HomeViewModel(ShellViewModel shell)
    {
        this.shell = shell;
        Games = new GamesTabViewModel(shell, mineOnly: false);
        MyGames = new GamesTabViewModel(shell, mineOnly: true);
        Chats = new ChatsTabViewModel(shell);
        Profile = new ProfileTabViewModel(shell);
        ShowGames = new Command(() => Tab = 0);
        ShowMyGames = new Command(() => Tab = 1);
        ShowChats = new Command(() => Tab = 2);
        ShowProfile = new Command(() => Tab = 3);
        Plus = new Command(() => shell.ShowToast("Creating games is not part of this demo"));
    }

    public GamesTabViewModel Games { get; }

    public GamesTabViewModel MyGames { get; }

    public ChatsTabViewModel Chats { get; }

    public ProfileTabViewModel Profile { get; }

    public Command ShowGames { get; }

    public Command ShowMyGames { get; }

    public Command ShowChats { get; }

    public Command ShowProfile { get; }

    public Command Plus { get; }

    public string ProfileInitial => SliceData.ProfileInitials.Substring(0, 1);

    public object Content => tab switch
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
            if (!SetProperty(ref tab, value))
                return;
            OnPropertyChanged(nameof(Content));
            OnPropertyChanged(nameof(GamesOpacity));
            OnPropertyChanged(nameof(MyGamesOpacity));
            OnPropertyChanged(nameof(ChatsOpacity));
            OnPropertyChanged(nameof(ProfileOpacity));
            OnPropertyChanged(nameof(ShowPlus));
            OnPropertyChanged(nameof(ShowFlatBar));
        }
    }

    /// <summary>The "+" button and the notched bar show on the Games and My games tabs only.</summary>
    public bool ShowPlus => tab < 2;

    /// <summary>Chats and Profile use a flat bar without a notch.</summary>
    public bool ShowFlatBar => tab >= 2;

    public double GamesOpacity => tab == 0 ? 1 : 0.45;

    public double MyGamesOpacity => tab == 1 ? 1 : 0.45;

    public double ChatsOpacity => tab == 2 ? 1 : 0.45;

    public double ProfileOpacity => tab == 3 ? 1 : 0.45;
}

/// <summary>One row of the games list. Texts and bitmaps are prepared once; Refresh updates the sign-up state.</summary>
public sealed class GameCardViewModel : ObservableObject
{
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("en-US");
    private readonly string lang;
    private readonly Action<Game> join;
    private string playersText = "";
    private bool joined;
    private bool canSignUp;

    public GameCardViewModel(Game game, string lang, Action<Game> join)
    {
        Game = game;
        this.lang = lang;
        this.join = join;
        Weekday = game.StartsAt.ToString("dddd", Culture).ToUpperInvariant();
        DateText = $"{game.StartsAt.Day}.{game.StartsAt.Month:00}.";
        TimeText = game.StartsAt.ToString("HH:mm", Culture);
        Thumbnail = AppAssets.Load(ThumbnailPath(game.SportId));
        SportIcon = AppAssets.Load($"sports/{game.SportId}.png");
        SportName = Strings.SportName(game.SportId, lang);
        DurationText = SliceData.DurationMinutes >= 60 ? $"{SliceData.DurationMinutes / 60}hr" : $"{SliceData.DurationMinutes}min";
        TotalPriceText = game.Price == 0 ? "Free" : $"{SliceData.TotalPrice(game):0} RSD";
        PerPlayerText = game.Price == 0 ? "Free" : $"{SliceData.PerPlayerPrice(game):0} RSD";
        SignUp = new Command(() => join(Game), () => canSignUp);
        Refresh();
    }

    public Game Game { get; }

    public string Weekday { get; }

    public string DateText { get; }

    public string TimeText { get; }

    public Bitmap? Thumbnail { get; }

    public Bitmap? SportIcon { get; }

    public string SportName { get; }

    public string DurationText { get; }

    public string TotalPriceText { get; }

    public string PerPlayerText { get; }

    public Command SignUp { get; }

    public string PlayersText
    {
        get => playersText;
        private set => SetProperty(ref playersText, value);
    }

    public bool Joined
    {
        get => joined;
        private set => SetProperty(ref joined, value);
    }

    public bool CanSignUp
    {
        get => canSignUp;
        private set
        {
            if (SetProperty(ref canSignUp, value))
                SignUp.RaiseCanExecuteChanged();
        }
    }

    public string SignUpText => Joined ? "Joined" : "Sign up";

    public void Refresh()
    {
        var players = CatalogState.Players(Game);
        var missing = CatalogState.Missing(Game);
        PlayersText = $"{players} ({missing} missing)";
        Joined = CatalogState.IsJoined(Game.Id);
        CanSignUp = !Joined && missing > 0;
        OnPropertyChanged(nameof(SignUpText));
    }

    public static string ThumbnailPath(string sportId) => "thumbnails/" + sportId switch
    {
        "football" => "football_one.jpeg",
        "basketball" => "basketball_parquete_one.jpeg",
        "tennis" => "tennis_outdoor_grass_one.jpeg",
        "table_tennis" => "table_tennis.jpeg",
        "badminton" => "badmintonOutdoorOne.jpeg",
        "volleyball" => "volleyball_concrete_one.jpeg",
        "padel" => "padelOutdoor.jpeg",
        "handball" => "handballOutdoorOne.jpeg",
        "running" => "running_1.jpeg",
        "cycling" => "cycling_1.jpeg",
        "swimming" => "swimming_1.jpeg",
        "hiking" => "hiking_1.jpeg",
        _ => "football_one.jpeg",
    };
}

public sealed class SportOption(string? id, string name, Bitmap? icon)
{
    public string? Id { get; } = id;

    public string Name { get; } = name;

    public Bitmap? Icon { get; } = icon;
}

public sealed class SortOption : ObservableObject
{
    private bool isSelected;

    public SortOption(string title, Action select)
    {
        Title = title;
        Select = new Command(select);
    }

    public string Title { get; }

    public Command Select { get; }

    public bool IsSelected
    {
        get => isSelected;
        set => SetProperty(ref isSelected, value);
    }
}

/// <summary>Games tab (all games) and My games tab (games the user signed up for): sort, filter and sport picker.</summary>
public sealed class GamesTabViewModel : ObservableObject
{
    private static readonly (double Lat, double Lon) Origin = (44.8125, 20.4612);
    private static readonly string[] SortTitles =
    [
        "Closest location",
        "Price ascending",
        "Price descending",
        "Earliest in time",
        "Latest in time",
    ];

    private readonly ShellViewModel shell;
    private readonly bool mineOnly;
    private readonly List<GameCardViewModel> all;
    private List<GameCardViewModel> visible = new();
    private SportOption? selectedSport;
    private int sortIndex;
    private bool sortOpen;
    private bool filterOpen;
    private double distanceKm = 100;
    private string minPrice = "";
    private string maxPrice = "";
    private double appliedDistanceKm = 100;
    private string appliedMinPrice = "";
    private string appliedMaxPrice = "";

    public GamesTabViewModel(ShellViewModel shell, bool mineOnly)
    {
        this.shell = shell;
        this.mineOnly = mineOnly;
        var lang = shell.Lang;
        all = Fixtures.Games.Select(g => new GameCardViewModel(g, lang, Open)).ToList();
        Sports =
        [
            new SportOption(null, "All sports", AppAssets.Load("sports/football.png")),
            .. Fixtures.Sports.Select(s => new SportOption(s.Id, Strings.SportName(s.Id, lang), AppAssets.Load($"sports/{s.Id}.png"))),
        ];
        selectedSport = Sports[0];
        SortOptions = SortTitles.Select((t, i) => new SortOption(t, () => SortIndex = i)).ToList();
        SortOptions[0].IsSelected = true;
        ToggleSort = new Command(() => { SortOpen = !SortOpen; FilterOpen = false; });
        ToggleFilter = new Command(OpenFilter);
        ApplyFilter = new Command(() => { appliedMinPrice = minPrice; appliedMaxPrice = maxPrice; appliedDistanceKm = distanceKm; FilterOpen = false; Rebuild(); });
        ResetFilter = new Command(() => { minPrice = ""; maxPrice = ""; distanceKm = 100; OnPropertyChanged(nameof(MinPrice)); OnPropertyChanged(nameof(MaxPrice)); OnPropertyChanged(nameof(DistanceKm)); OnPropertyChanged(nameof(DistanceText)); });
        CancelFilter = new Command(() => FilterOpen = false);
        CatalogState.Changed += Refresh;
        Rebuild();
    }

    public string Title => mineOnly ? "My games" : "Available games";

    public IReadOnlyList<SportOption> Sports { get; }

    public IReadOnlyList<SortOption> SortOptions { get; }

    public IReadOnlyList<GameCardViewModel> Visible => visible;

    public Command ToggleSort { get; }

    public Command ToggleFilter { get; }

    public Command ApplyFilter { get; }

    public Command ResetFilter { get; }

    public Command CancelFilter { get; }

    public SportOption? SelectedSport
    {
        get => selectedSport;
        set
        {
            if (value is not null && SetProperty(ref selectedSport, value))
                Rebuild();
        }
    }

    public bool SortOpen
    {
        get => sortOpen;
        set => SetProperty(ref sortOpen, value);
    }

    public bool FilterOpen
    {
        get => filterOpen;
        set => SetProperty(ref filterOpen, value);
    }

    /// <summary>Selected sort index; <see cref="SortOption.Index"/> matches this value.</summary>
    public int SortIndex
    {
        get => sortIndex;
        set
        {
            if (SetProperty(ref sortIndex, value))
            {
                for (var i = 0; i < SortOptions.Count; i++)
                    SortOptions[i].IsSelected = i == value;
                SortOpen = false;
                Rebuild();
            }
        }
    }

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

    public double DistanceKm
    {
        get => distanceKm;
        set
        {
            if (SetProperty(ref distanceKm, Math.Round(value)))
                OnPropertyChanged(nameof(DistanceText));
        }
    }

    public string DistanceText => ((int)distanceKm).ToString();

    private void OpenFilter()
    {
        minPrice = appliedMinPrice;
        maxPrice = appliedMaxPrice;
        distanceKm = appliedDistanceKm;
        OnPropertyChanged(nameof(MinPrice));
        OnPropertyChanged(nameof(MaxPrice));
        OnPropertyChanged(nameof(DistanceKm));
        OnPropertyChanged(nameof(DistanceText));
        FilterOpen = true;
        SortOpen = false;
    }

    /// <summary>Opens the details of a tapped card.</summary>
    public void OpenCard(GameCardViewModel card) => Open(card.Game);

    private void Open(Game game) => shell.Push(new GameDetailsViewModel(shell, game));

    private void Refresh()
    {
        foreach (var card in all)
            card.Refresh();
        if (mineOnly)
            Rebuild();
    }

    private void Rebuild()
    {
        var sportId = selectedSport?.Id;
        var hasMin = double.TryParse(appliedMinPrice, NumberStyles.Number, CultureInfo.InvariantCulture, out var min);
        var hasMax = double.TryParse(appliedMaxPrice, NumberStyles.Number, CultureInfo.InvariantCulture, out var max);
        IEnumerable<GameCardViewModel> query = all;
        if (mineOnly)
            query = query.Where(c => c.Joined);
        if (sportId is not null)
            query = query.Where(c => c.Game.SportId == sportId);
        if (hasMin)
            query = query.Where(c => (double)c.Game.Price >= min);
        if (hasMax)
            query = query.Where(c => (double)c.Game.Price <= max);
        query = query.Where(c => Distance(c.Game) <= appliedDistanceKm);
        query = sortIndex switch
        {
            1 => query.OrderBy(c => c.Game.Price).ThenBy(c => c.Game.Id),
            2 => query.OrderByDescending(c => c.Game.Price).ThenBy(c => c.Game.Id),
            3 => query.OrderBy(c => c.Game.StartsAt).ThenBy(c => c.Game.Id),
            4 => query.OrderByDescending(c => c.Game.StartsAt).ThenBy(c => c.Game.Id),
            _ => query.OrderBy(c => Distance(c.Game)).ThenBy(c => c.Game.Id),
        };
        visible = query.ToList();
        OnPropertyChanged(nameof(Visible));
    }

    /// <summary>Approximate distance in km from the Belgrade origin (the Shared games are all in Belgrade).</summary>
    private static double Distance(Game game)
    {
        var dLat = (game.Latitude - Origin.Lat) * 111.0;
        var dLon = (game.Longitude - Origin.Lon) * 111.0 * Math.Cos(Origin.Lat * Math.PI / 180);
        return Math.Sqrt(dLat * dLat + dLon * dLon);
    }
}

/// <summary>Game details: summary chip, details card, map, share and sign up.</summary>
public sealed class GameDetailsViewModel : ObservableObject
{
    private readonly ShellViewModel shell;
    private readonly Game game;
    private readonly string sportName;

    public GameDetailsViewModel(ShellViewModel shell, Game game)
    {
        this.shell = shell;
        this.game = game;
        sportName = Strings.SportName(game.SportId, shell.Lang);
        SportIcon = AppAssets.Load($"sports/{game.SportId}.png");
        Map = AppAssets.Load("images/map.jpg");
        Back = new Command(() => shell.Back());
        Share = new Command(() => _ = shell.Platform.ShareTextAsync($"{sportName} - {game.Place}"));
        OpenMap = new Command(() => _ = OpenMapAsync());
        PlayersOverview = new Command(() => shell.ShowToast("Not part of this demo"));
        SignUp = new Command(() => { CatalogState.Join(game.Id); Refresh(); shell.ShowToast("Signed up"); }, () => CanSignUp);
        Refresh();
    }

    public Bitmap? Map { get; }

    public Bitmap? SportIcon { get; }

    public Command Back { get; }

    public Command Share { get; }

    public Command OpenMap { get; }

    public Command PlayersOverview { get; }

    public Command SignUp { get; }

    public string SportName => sportName;

    public string LongDate => game.StartsAt.ToString("d. MMMM yyyy", CultureInfo.GetCultureInfo("en-US"));

    public string TimeRange => $"{game.StartsAt:HH:mm} - {game.StartsAt.AddMinutes(SliceData.DurationMinutes):HH:mm}";

    public string Organizer => SliceData.Organizer(game);

    public string OrganizerInitials => SliceData.Initials(SliceData.Organizer(game));

    public string Place => game.Place;

    public string TotalPriceText => game.Price == 0 ? "Free" : $"{SliceData.TotalPrice(game):0} RSD";

    public string PerPlayerText => game.Price == 0 ? "Free" : $"{SliceData.PerPlayerPrice(game):0} RSD per player";

    /// <summary>Initials of the players already signed up, plus the user once joined.</summary>
    public IReadOnlyList<string> PlayerInitials
    {
        get
        {
            var names = SliceData.PlayerNames(game).ToList();
            if (CatalogState.IsJoined(game.Id))
                names.Add(SliceData.Me);
            return names.Select(SliceData.Initials).ToList();
        }
    }

    public string PlayersText => $"{CatalogState.Players(game)} ({CatalogState.Missing(game)} missing)";

    public string SignUpText => CatalogState.IsJoined(game.Id) ? "Joined" : "Sign up";

    public bool CanSignUp => !CatalogState.IsJoined(game.Id) && CatalogState.Missing(game) > 0;

    private void Refresh()
    {
        OnPropertyChanged(nameof(PlayerInitials));
        OnPropertyChanged(nameof(PlayersText));
        OnPropertyChanged(nameof(SignUpText));
        OnPropertyChanged(nameof(CanSignUp));
        SignUp.RaiseCanExecuteChanged();
    }

    private async Task OpenMapAsync()
    {
        if (!await shell.Platform.OpenMapsAsync(game.Latitude, game.Longitude, game.Place))
            shell.ShowToast("Not available");
    }
}
