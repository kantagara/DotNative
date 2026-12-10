using System.Globalization;
using FniSlice.Shared;
using FniSlice.Uno.Controls;
using FniSlice.Uno.Models;
using FniSlice.Uno.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;

namespace FniSlice.Uno.Pages;

public sealed partial class HomePage : Page
{
    // Search origin for "Closest location" and the distance filter (central Belgrade, the fixtures' area).
    private const double OriginLatitude = 44.8125;
    private const double OriginLongitude = 20.4612;

    private const string TermsUrl = "https://fni.app/terms";
    private const string PrivacyUrl = "https://fni.app/privacy";

    private readonly List<GameItem> allGames = Fixtures.Games.Select(g => new GameItem(g)).ToList();
    private readonly List<ChatRow> allChats = Fixtures.Chats.Select(c => new ChatRow(c)).ToList();
    private readonly List<SportChoice> sportChoices = [];

    private string? selectedSport;
    private int sortIndex;
    private decimal? minPrice;
    private decimal? maxPrice;
    private double maxDistanceKm = 100;
    private bool showingMine;
    private int tab;

    public HomePage()
    {
        InitializeComponent();
        var lang = App.Lang;

        sportChoices.Add(new SportChoice(null, "All sports"));
        foreach (var sport in Fixtures.Sports)
            sportChoices.Add(new SportChoice(sport.Id, Strings.SportName(sport.Id, lang)));
        SportList.ItemsSource = sportChoices;

        ChatsList.ItemsSource = allChats;
        DarkSwitch.IsOn = App.Preferences.Get("dark") != "0";
        ApplySortHighlight();
        ApplyFilters();
        ShowTab(0);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        StartupProbe.MarkFirstFrame();
        if (ScrollBench.Requested(App.ApplicationId))
            StartScrollBench();
    }

    /// <summary>Benchmark mode: once the games list has a scrollable height, run the fixed scroll.</summary>
    private void StartScrollBench()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) =>
        {
            var scroll = FindScrollViewer(GamesList);
            if (scroll is null || scroll.ScrollableHeight <= 0)
                return;
            timer.Stop();
            var max = scroll.ScrollableHeight;
            ScrollBench.Run(offset => scroll.ChangeView(null, offset, null, disableAnimation: true), max);
        };
        timer.Start();
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer scroll)
                return scroll;
            if (FindScrollViewer(child) is { } nested)
                return nested;
        }
        return null;
    }

    // Tabs: 0 Games, 1 My games, 2 Chats, 3 Profile.
    private void OnTab(object sender, RoutedEventArgs e) => ShowTab(int.Parse((string)((Button)sender).Tag, CultureInfo.InvariantCulture));

    private void ShowTab(int index)
    {
        tab = index;
        showingMine = index == 1;
        GamesPane.Visibility = index <= 1 ? Visibility.Visible : Visibility.Collapsed;
        ChatsPane.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        ProfilePane.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;
        AddButton.Visibility = AddNotch.Visibility = index <= 1 ? Visibility.Visible : Visibility.Collapsed;
        GamesTitle.Text = showingMine ? "My games" : "Available games";
        var selected = (Brush)Application.Current.Resources["TextBrush"];
        var muted = (Brush)Application.Current.Resources["MutedBrush"];
        TabGamesIcon.Foreground = index == 0 ? selected : muted;
        TabMineIcon.Foreground = index == 1 ? selected : muted;
        TabChatsIcon.Foreground = index == 2 ? selected : muted;
        TabProfileCircle.Fill = index == 3 ? (Brush)Application.Current.Resources["PrimaryBrush"] : muted;
        ApplyFilters();
    }

    private void OnAddGame(object sender, RoutedEventArgs e) =>
        Toast.Show(Root, "Creating games is not part of this demo");

    // Sport dropdown.

    private void OnSportPicked(object sender, ItemClickEventArgs e)
    {
        var choice = (SportChoice)e.ClickedItem;
        selectedSport = choice.Id;
        SportButtonText.Text = choice.Name;
        SportButtonIcon.Source = choice.Icon;
        SportFlyout.Hide();
        ApplyFilters();
    }

    // Sort panel.

    private void OnToggleSort(object sender, RoutedEventArgs e)
    {
        FilterPanel.Visibility = Visibility.Collapsed;
        SortPanel.Visibility = SortPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnSortPicked(object sender, RoutedEventArgs e)
    {
        sortIndex = int.Parse((string)((Button)sender).Tag, CultureInfo.InvariantCulture);
        SortPanel.Visibility = Visibility.Collapsed;
        ApplySortHighlight();
        ApplyFilters();
    }

    private void ApplySortHighlight()
    {
        var texts = new[] { Sort0, Sort1, Sort2, Sort3, Sort4 };
        for (var i = 0; i < texts.Length; i++)
        {
            var selected = i == sortIndex;
            texts[i].FontFamily = (FontFamily)Application.Current.Resources[selected ? "BoldFont" : "RegularFont"];
            texts[i].Foreground = (Brush)Application.Current.Resources[selected ? "PrimaryBrush" : "TextBrush"];
        }
    }

    // Filter panel.

    private void OnToggleFilter(object sender, RoutedEventArgs e)
    {
        SortPanel.Visibility = Visibility.Collapsed;
        if (FilterPanel.Visibility == Visibility.Visible)
        {
            FilterPanel.Visibility = Visibility.Collapsed;
            return;
        }
        MinPriceBox.Text = minPrice?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        MaxPriceBox.Text = maxPrice?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        DistanceBox.Text = maxDistanceKm.ToString(CultureInfo.InvariantCulture);
        FilterError.Visibility = Visibility.Collapsed;
        FilterPanel.Visibility = Visibility.Visible;
    }

    private void OnFilterApply(object sender, RoutedEventArgs e)
    {
        var validMin = TryParseOptional(MinPriceBox.Text, out var min);
        var validMax = TryParseOptional(MaxPriceBox.Text, out var max);
        var validDistance = double.TryParse(DistanceBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var km)
            && km >= 0
            && km <= 200;
        if (!validMin || !validMax || !validDistance || (min is { } lo && max is { } hi && lo > hi))
        {
            FilterError.Text = "Enter valid prices, and a distance from 0 to 200.";
            FilterError.Visibility = Visibility.Visible;
            return;
        }
        minPrice = min;
        maxPrice = max;
        maxDistanceKm = km;
        FilterPanel.Visibility = Visibility.Collapsed;
        ApplyFilters();
    }

    private void OnFilterReset(object sender, RoutedEventArgs e)
    {
        minPrice = null;
        maxPrice = null;
        maxDistanceKm = 100;
        MinPriceBox.Text = string.Empty;
        MaxPriceBox.Text = string.Empty;
        DistanceBox.Text = "100";
        FilterError.Visibility = Visibility.Collapsed;
        ApplyFilters();
    }

    private void OnFilterCancel(object sender, RoutedEventArgs e) => FilterPanel.Visibility = Visibility.Collapsed;

    private static bool TryParseOptional(string text, out decimal? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text))
            return true;
        if (!decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) || parsed < 0)
            return false;
        value = parsed;
        return true;
    }

    // Games list.

    private void ApplyFilters()
    {
        IEnumerable<GameItem> query = allGames;
        if (showingMine)
            query = query.Where(game => game.SignedUp);
        if (selectedSport is not null)
            query = query.Where(game => game.SportId == selectedSport);
        if (minPrice is { } min)
            query = query.Where(game => game.PricePerPlayer >= min);
        if (maxPrice is { } max)
            query = query.Where(game => game.PricePerPlayer <= max);
        query = query.Where(game => DistanceKm(game.Game) <= maxDistanceKm);

        query = sortIndex switch
        {
            0 => query.OrderBy(game => DistanceKm(game.Game)),
            1 => query.OrderBy(game => game.PricePerPlayer),
            2 => query.OrderByDescending(game => game.PricePerPlayer),
            3 => query.OrderBy(game => game.StartsAt),
            _ => query.OrderByDescending(game => game.StartsAt),
        };
        GamesList.ItemsSource = query.ToList();
    }

    private static double DistanceKm(Game game)
    {
        const double earthRadiusKm = 6371;
        var lat1 = OriginLatitude * Math.PI / 180;
        var lat2 = game.Latitude * Math.PI / 180;
        var dLat = (game.Latitude - OriginLatitude) * Math.PI / 180;
        var dLon = (game.Longitude - OriginLongitude) * Math.PI / 180;
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
            + Math.Cos(lat1) * Math.Cos(lat2) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * earthRadiusKm * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }

    private void OnGameClick(object sender, ItemClickEventArgs e) =>
        App.RootFrame.Navigate(typeof(GameDetailsPage), e.ClickedItem);

    private void OnSignUp(object sender, RoutedEventArgs e)
    {
        var item = (GameItem)((Button)sender).Tag;
        if (item.SignedUp)
            return;
        item.SignedUp = true;
        item.Players++;
        Toast.Show(Root, "Signed up");
    }

    // Chats.

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        var query = SearchBox.Text.Trim();
        ChatsList.ItemsSource = allChats
            .Where(chat => query.Length == 0 || chat.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private void OnChatClick(object sender, ItemClickEventArgs e) =>
        App.RootFrame.Navigate(typeof(ChatRoomPage), ((ChatRow)e.ClickedItem).Chat);

    private void OnAddChat(object sender, RoutedEventArgs e) => Toast.Show(Root, "Not part of this demo");

    // Profile.

    private async void OnPhotoTapped(object sender, TappedRoutedEventArgs e)
    {
        var picker = new FileOpenPicker
        {
            ViewMode = PickerViewMode.Thumbnail,
            SuggestedStartLocation = PickerLocationId.PicturesLibrary,
        };
        picker.FileTypeFilter.Add(".jpg");
        picker.FileTypeFilter.Add(".jpeg");
        picker.FileTypeFilter.Add(".png");

        var file = await picker.PickSingleFileAsync();
        if (file is null)
            return;

        var bitmap = new BitmapImage();
        using (var stream = await file.OpenReadAsync())
        {
            await bitmap.SetSourceAsync(stream);
        }
        AvatarBorder.Background = new ImageBrush { ImageSource = bitmap, Stretch = Stretch.UniformToFill };
        AvatarInitials.Visibility = Visibility.Collapsed;
    }

    private void OnRowClick(object sender, RoutedEventArgs e)
    {
        switch ((string)((Button)sender).Tag)
        {
            case "language":
                LangOverlay.Visibility = Visibility.Visible;
                break;
            case "terms":
                _ = BrowserLauncher.OpenAsync(TermsUrl);
                break;
            case "privacy":
                _ = BrowserLauncher.OpenAsync(PrivacyUrl);
                break;
            case "signout":
                App.Secure.Remove("token");
                App.RootFrame.Navigate(typeof(LandingPage));
                App.RootFrame.BackStack.Clear();
                break;
            default:
                Toast.Show(Root, "Not part of this demo");
                break;
        }
    }

    private void OnDarkToggled(object sender, RoutedEventArgs e)
    {
        var dark = DarkSwitch.IsOn;
        App.RootFrame.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        App.Preferences.Set("dark", dark ? "1" : "0");
    }

    private void OnLanguageApplied(object? sender, string code)
    {
        App.Preferences.Set("lang", code);
        App.Lang = code == "sr" ? "sr" : "en";
        LangOverlay.Visibility = Visibility.Collapsed;
    }
}
