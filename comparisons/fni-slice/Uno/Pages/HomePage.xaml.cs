using System.Globalization;
using FniSlice.Shared;
using FniSlice.Uno.Models;
using FniSlice.Uno.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;

namespace FniSlice.Uno.Pages;

/// <summary>The signed-in screen: Games, My games, Chats and Profile behind one tab bar.</summary>
public sealed partial class HomePage : Page
{
    private static readonly string[] SortKeys =
    [
        "closestLocation",
        "priceUp",
        "priceDown",
        "timeClosest",
        "timeLatest",
    ];

    private int tab;
    private string? sport;
    private int sort;
    private bool finished;
    private string sheet = "";
    private (string Min, string Max, string Distance) filter = ("", "", "100");
    private bool languageOpen;
    private bool benchStarted;

    public HomePage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.NavigationMode == NavigationMode.New)
        {
            (tab, sport, sort, finished, sheet) = (0, null, 0, false, "");
            filter = ("", "", "100");
            languageOpen = false;
            SearchBox.Text = "";
            Refresh();
        }
        else if (tab == 1)
            ShowGames();
        else if (tab == 2)
            ShowChats();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        App.LanguageChanged += Refresh;
        App.ThemeChanged += Refresh;
        App.InsetsChanged += ApplyInsets;
        StartupProbe.MarkFirstFrame();
        if (ScrollBench.Requested(App.ApplicationId) && !benchStarted)
        {
            benchStarted = true;
            StartScrollBench();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        App.LanguageChanged -= Refresh;
        App.ThemeChanged -= Refresh;
        App.InsetsChanged -= ApplyInsets;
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
            // The benchmark speaks device points; the list is laid out in 375-wide units.
            ScrollBench.Run(
                offset => scroll.ChangeView(null, offset / App.Scale, null, disableAnimation: true),
                scroll.ScrollableHeight * App.Scale
            );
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

    /// <summary>Applies the language and theme to everything that is not a theme brush.</summary>
    private void Refresh()
    {
        var theme = App.Dark ? "dark" : "light";
        Tab0Icon.Source = L.Image($"icons/tab_home_{theme}.png");
        Tab1Icon.Source = L.Image($"icons/tab_games_{theme}.png");
        Tab2Icon.Source = L.Image($"icons/tab_chat_{theme}.png");
        SportArrow.Source = L.InkTint("icons/arrow_down.png");
        SortIcon.Source = L.InkTint("icon/sort.png");
        FilterIcon.Source = L.InkTint("icon/filter.png");
        EditIcon.Source = Art.Tint(
            "icons/edit.png",
            App.Dark
                ? Windows.UI.Color.FromArgb(255, 38, 38, 38)
                : Windows.UI.Color.FromArgb(255, 217, 217, 217)
        );

        UpcomingText.Text = L.Get("upcoming");
        FinishedText.Text = L.Get("finished");
        LimitNote.Text = L.Get("filterMyGamesLimit");
        FilterTitle.Text = L.Get("filter");
        MinLabel.Text = L.Get("filterMinPrice");
        MaxLabel.Text = L.Get("filterMaxPrice");
        DistanceLabel.Text = L.Get("filterDistanceKm");
        ApplyText.Text = L.Get("filterApply");
        ResetText.Text = L.Get("filterReset");
        CancelText.Text = L.Get("filterCancel");
        ChatsTitle.Text = L.Get("chats");
        SearchBox.PlaceholderText = L.Get("search");
        ProfileInitials.Text = SliceData.ProfileInitials;
        HelloText.Text = $"{L.Get("hello")}, {SliceData.FirstName}";
        NicknameText.Text = SliceData.Nickname;
        PhoneText.Text = SliceData.Phone;
        ChooseText.Text = L.Get("choose");
        ShowTab(tab);
    }

    private void ApplyInsets()
    {
        var v = App.VScale;
        GamesTab.Margin = new Thickness(16, App.Top + (tab == 1 ? 8 * v : 0), 16, 0);
        ChatsTab.Margin = new Thickness(16, App.Top + 16 * v, 16, 16 * v);
        ProfileContent.Margin = new Thickness(16, App.Top + 24 * v, 16, 24);
        TabBar.Height = 98 + App.Bottom;
    }

    // Tabs: 0 Games, 1 My games, 2 Chats, 3 Profile.
    private void OnTab(object sender, RoutedEventArgs e) =>
        ShowTab(int.Parse((string)((Button)sender).Tag, CultureInfo.InvariantCulture));

    private void ShowTab(int index)
    {
        if (tab != index)
            sheet = "";
        tab = index;
        ApplyInsets();
        Root.Background = App.Brush(tab == 2 ? "PageBrush" : "SecondaryBrush");
        GamesTab.Visibility = Shown(tab < 2);
        ChatsTab.Visibility = Shown(tab == 2);
        ProfileTab.Visibility = Shown(tab == 3);
        Tab0.Opacity = tab == 0 ? 1 : .2;
        Tab1.Opacity = tab == 1 ? 1 : .2;
        Tab2.Opacity = tab == 2 ? 1 : .2;
        Tab3.Opacity = tab == 3 ? 1 : .2;
        // The notch holds the round + button, which only the two games tabs have.
        CreateButton.Visibility = Shown(tab < 2);
        BarImage.Source = L.Image(
            $"images/tab_bar_{(App.Dark ? "dark" : "light")}{(tab < 2 ? "_notch" : "")}.png"
        );

        if (tab < 2)
        {
            Headline.Text = L.Get(tab == 0 ? "availableDates" : "myDates");
            Periods.Visibility = Shown(tab == 1);
            DrawPeriods();
            DrawSportButton();
            DrawSheet();
            ShowGames();
        }
        else if (tab == 2)
            ShowChats();
        else
            DrawProfile();
    }

    private static Visibility Shown(bool shown) =>
        shown ? Visibility.Visible : Visibility.Collapsed;

    // ---- Games and My games ----

    /// <summary>Rebuilds the list from the current tab, sport, order and filter.</summary>
    private void ShowGames()
    {
        var games =
            tab == 0
                ? SliceStore.Games(
                    new GameQuery(
                        sport,
                        Number(filter.Min),
                        Number(filter.Max),
                        (double)(Number(filter.Distance) ?? 100),
                        (GameSort)sort
                    )
                )
            : finished ? []
            : SliceStore.MyGames(sport);
        GamesList.ItemsSource = games.Select(game => new GameItem(game, tab == 1)).ToList();
        EmptyText.Text =
            games.Count > 0
                ? ""
                : L.Get(
                    tab == 0 ? "noGames"
                    : finished ? "noFinishedGames"
                    : "noUpcomingGames"
                );
    }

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

    private void DrawPeriods()
    {
        UpcomingButton.Background = App.Brush(finished ? "TransparentBrush" : "PeriodBrush");
        FinishedButton.Background = App.Brush(finished ? "PeriodBrush" : "TransparentBrush");
        UpcomingText.Foreground = finished ? App.Brush("TextBrush") : White;
        FinishedText.Foreground = finished ? White : App.Brush("TextBrush");
    }

    private static readonly Brush White = new SolidColorBrush(
        Windows.UI.Color.FromArgb(255, 255, 255, 255)
    );

    private void OnPeriod(object sender, RoutedEventArgs e)
    {
        finished = sender == FinishedButton;
        DrawPeriods();
        ShowGames();
    }

    private void DrawSportButton()
    {
        var choice = new SportChoice(sport);
        SportIcon.Fill = new ImageBrush
        {
            ImageSource = choice.Icon,
            Stretch = Stretch.UniformToFill,
        };
        SportText.Text = choice.Name;
    }

    private void OnSheet(object sender, RoutedEventArgs e)
    {
        var next = (string)((Button)sender).Tag;
        sheet = sheet == next ? "" : next;
        if (sheet == "filter")
        {
            (MinBox.Text, MaxBox.Text, DistanceBox.Text) = filter;
            FilterNote.Text = L.Get("filterDistanceHint");
        }
        DrawSheet();
    }

    /// <summary>The open sheet: sports, order or filter. My games only filters by sport.</summary>
    private void DrawSheet()
    {
        var limited = tab == 1 && sheet is "sort" or "filter";
        SportSheet.Visibility = Shown(sheet == "sports");
        SortSheet.Visibility = Shown(sheet == "sort" && !limited);
        FilterSheet.Visibility = Shown(sheet == "filter" && !limited);
        LimitNote.Visibility = Shown(limited);

        if (sheet == "sports")
        {
            SportRows.Children.Clear();
            SportRows.Children.Add(SportRow(new SportChoice(null)));
            foreach (var item in Fixtures.Sports)
                SportRows.Children.Add(SportRow(new SportChoice(item.Id)));
        }
        if (sheet == "sort" && !limited)
        {
            SortRows.Children.Clear();
            for (var i = 0; i < SortKeys.Length; i++)
            {
                var index = i;
                var row = new Button
                {
                    Style = (Style)Application.Current.Resources["Tap"],
                    Height = 40,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Content = Label(
                        L.Get(SortKeys[i]),
                        i == sort ? "BoldFont" : "RegularFont",
                        16,
                        i == sort ? "PrimaryBrush" : "TextBrush"
                    ),
                };
                row.Click += (_, _) =>
                {
                    sort = index;
                    sheet = "";
                    DrawSheet();
                    ShowGames();
                };
                SortRows.Children.Add(row);
            }
        }
    }

    private Button SportRow(SportChoice choice)
    {
        var icon = new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = 20,
            Height = 20,
            Fill = new ImageBrush { ImageSource = choice.Icon, Stretch = Stretch.UniformToFill },
        };
        var row = new Button
        {
            Style = (Style)Application.Current.Resources["Tap"],
            Height = 44,
            Padding = new Thickness(14, 0, 14, 0),
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 16,
                Children = { icon, Label(choice.Name, "RegularFont", 16, "TextBrush") },
            },
        };
        row.Click += (_, _) =>
        {
            sport = choice.Id;
            sheet = "";
            DrawSportButton();
            DrawSheet();
            ShowGames();
        };
        return row;
    }

    private static TextBlock Label(string text, string font, double size, string brush) =>
        new()
        {
            Text = text,
            FontFamily = (FontFamily)Application.Current.Resources[font],
            FontSize = size,
            Foreground = App.Brush(brush),
            VerticalAlignment = VerticalAlignment.Center,
        };

    private void OnFilterApply(object sender, RoutedEventArgs e)
    {
        var next = (MinBox.Text, MaxBox.Text, DistanceBox.Text);
        if (!Valid(next))
        {
            FilterNote.Text = L.Get("filterInvalidRange");
            return;
        }
        filter = next;
        sheet = "";
        DrawSheet();
        ShowGames();
    }

    private void OnFilterReset(object sender, RoutedEventArgs e)
    {
        (MinBox.Text, MaxBox.Text, DistanceBox.Text) = ("", "", "100");
        FilterNote.Text = L.Get("filterDistanceHint");
    }

    private void OnFilterCancel(object sender, RoutedEventArgs e)
    {
        sheet = "";
        DrawSheet();
    }

    private void OnOpenGame(object sender, RoutedEventArgs e) =>
        App.RootFrame.Navigate(typeof(GameDetailsPage), ((FrameworkElement)sender).DataContext);

    private void OnCreate(object sender, RoutedEventArgs e) => App.NotInDemo();

    private void OnNotPart(object sender, RoutedEventArgs e) => App.NotInDemo();

    // ---- Chats ----

    private void ShowChats()
    {
        ChatsList.ItemsSource = SliceStore
            .Chats(SearchBox.Text)
            .Select(chat => new ChatRow(chat))
            .ToList();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (tab == 2)
            ShowChats();
    }

    private void OnOpenChat(object sender, RoutedEventArgs e) =>
        App.RootFrame.Navigate(
            typeof(ChatRoomPage),
            ((ChatRow)((FrameworkElement)sender).DataContext).Chat
        );

    // ---- Profile ----

    private void DrawProfile()
    {
        var rows = ProfileRows.Children;
        rows.Clear();
        rows.Add(Row("addOrChangeSport", App.NotInDemo));
        rows.Add(Row("editProfile", App.NotInDemo));
        rows.Add(DarkModeRow());
        rows.Add(
            Row(
                "language",
                () =>
                {
                    languageOpen = !languageOpen;
                    DrawProfile();
                }
            )
        );
        if (languageOpen)
            rows.Add(LanguageRow());
        rows.Add(Row("termsOfService", App.NotInDemo));
        rows.Add(Row("privacyPolicyLabel", App.NotInDemo));
        rows.Add(Row("adPlacementPrivacyOptions", App.NotInDemo));
        rows.Add(Row("signOut", App.SignOut));
    }

    private static Button Row(string key, Action tap, UIElement? trailing = null)
    {
        var grid = new Grid
        {
            MinHeight = 56,
            BorderBrush = App.Brush("RowLineBrush"),
            BorderThickness = new Thickness(0, 0, 0, .5),
        };
        grid.Children.Add(
            Label(L.Get(key), trailing is null ? "MediumFont" : "RegularFont", 16, "TextBrush")
        );
        var end =
            trailing
            ?? new Image
            {
                Width = 20,
                Height = 20,
                Source = L.InkTint("icons/arrow_right.png"),
            };
        ((FrameworkElement)end).HorizontalAlignment = HorizontalAlignment.Right;
        ((FrameworkElement)end).VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(end);
        var row = new Button
        {
            Style = (Style)Application.Current.Resources["Tap"],
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = grid,
        };
        row.Click += (_, _) => tap();
        return row;
    }

    // HomeProfile's own switch: 54 x 32, the knob 28 wide.
    private static Button DarkModeRow()
    {
        var track = new Grid
        {
            Width = 54,
            Height = 32,
            Background = App.Dark
                ? App.Brush("PrimaryBrush")
                : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 120, 120, 128)),
            CornerRadius = new CornerRadius(16),
        };
        track.Children.Add(
            new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 28,
                Height = 28,
                Fill = White,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(App.Dark ? 24 : 2, 2, 0, 0),
            }
        );
        return Row("darkMode", () => App.SetDark(!App.Dark), track);
    }

    private static Grid LanguageRow()
    {
        var row = new Grid { Padding = new Thickness(0, 16, 0, 16) };
        (string Code, string Flag, string Name)[] languages =
        [
            ("sr", "serbia", "Srpski"),
            ("en", "uk", "English"),
            ("ru", "ru", "Русский"),
        ];
        for (var i = 0; i < languages.Length; i++)
        {
            var (code, flag, name) = languages[i];
            row.ColumnDefinitions.Add(
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }
            );
            var label = Label(name, "RegularFont", 12, "TextBrush");
            label.HorizontalAlignment = HorizontalAlignment.Center;
            var choice = new Button
            {
                Style = (Style)Application.Current.Resources["Tap"],
                HorizontalAlignment = HorizontalAlignment.Center,
                Padding = new Thickness(8),
                CornerRadius = new CornerRadius(12),
                Background = App.Brush(
                    App.Lang == code ? "SelectedLanguageBrush" : "TransparentBrush"
                ),
                Content = new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        new Microsoft.UI.Xaml.Shapes.Ellipse
                        {
                            Width = 40,
                            Height = 40,
                            Fill = new ImageBrush
                            {
                                ImageSource = L.Image($"flags/{flag}.png"),
                                Stretch = Stretch.UniformToFill,
                            },
                        },
                        label,
                    },
                },
            };
            choice.Click += (_, _) => App.SetLanguage(code);
            Grid.SetColumn(choice, i);
            row.Children.Add(choice);
        }
        return row;
    }
}
