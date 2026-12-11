using FniSlice.Maui.Services;
using FniSlice.Shared;
using Microsoft.Maui.Controls.Shapes;

namespace FniSlice.Maui.Views;

/// <summary>Signed-in host (HomeScreen.cs, HomeTabBar.cs): Games, My games, Chats and Profile with the bottom bar.</summary>
public sealed class HomePage : ContentPage
{
    private readonly AppState _state;
    private readonly View?[] _tabs = new View?[4];
    private readonly View[] _icons;
    private readonly Grid _panes;
    private readonly Grid _bar = new() { SafeAreaEdges = SafeAreaEdges.None };
    private readonly Image _shape = new() { Aspect = Aspect.Fill, InputTransparent = true };
    private readonly Border _create;
    private int _index = -1;
    private string _art = "";
    private bool _benchStarted;

    public HomePage(AppState state, int tab = 0)
    {
        _state = state;
        var r = Ui.R;
        NavigationPage.SetHasNavigationBar(this, false);
        SafeAreaEdges = SafeAreaEdges.None;

        // The page content stays under the status bar; the bar runs to the bottom edge of the screen.
        _panes = new Grid
        {
            SafeAreaEdges = new SafeAreaEdges(
                SafeAreaRegions.None,
                SafeAreaRegions.Container,
                SafeAreaRegions.None,
                SafeAreaRegions.None
            ),
        };

        var profile = Ui.Avatar(SliceData.FirstName, 28 * r);
        var theme = Theme.Dark ? "dark" : "light";
        _icons = new View[]
        {
            Ui.Img($"icons/tab_home_{theme}.png", 24 * r, 24 * r),
            Ui.Img($"icons/tab_games_{theme}.png", 24 * r * 64 / 72, 24 * r),
            Ui.Img($"icons/tab_chat_{theme}.png", 24 * r, 24 * r),
            profile,
        };
        // As the real bar's flex row: every slot is its icon plus an equal share of the free width.
        double[] icons = [24 * r, 24 * r * 24 / 27, 24 * r, 28 * r];
        var share = (Ui.Width - (16 + 56) * r - icons.Sum()) / 4;
        var slots = new Grid
        {
            ColumnDefinitions =
            {
                new(icons[0] + share),
                new(icons[1] + share),
                new(56 * r),
                new(icons[2] + share),
                new(icons[3] + share),
            },
            Padding = new Thickness(8 * r, 0),
            HeightRequest = 98 * r,
            VerticalOptions = LayoutOptions.Start,
            SafeAreaEdges = SafeAreaEdges.None,
        };
        for (var i = 0; i < 4; i++)
        {
            var index = i;
            _icons[i].HorizontalOptions = _icons[i].VerticalOptions = LayoutOptions.Center;
            var slot = new Grid
            {
                HeightRequest = 64 * r,
                VerticalOptions = LayoutOptions.Center,
                BackgroundColor = Colors.Transparent,
                Children = { _icons[i] },
            };
            slots.Add(Ui.OnTap(slot, () => ShowTab(index)), i < 2 ? i : i + 1);
        }
        _bar.Add(_shape);
        _bar.Add(slots);

        _create = Ui.Box(
            Ui.Text("+", 32 * r, "Bold", Colors.White, TextAlignment.Center),
            Theme.Primary,
            28 * r
        );
        _create.WidthRequest = _create.HeightRequest = 56 * r;
        _create.HorizontalOptions = LayoutOptions.Center;
        _create.VerticalOptions = LayoutOptions.Start;
        _create.Margin = new Thickness(0, -28 * r, 0, 0);
        Ui.OnTap(_create, () => Ui.NotInDemo(state));

        var root = new Grid
        {
            SafeAreaEdges = SafeAreaEdges.None,
            RowDefinitions = { new(GridLength.Star), new(GridLength.Auto) },
        };
        root.Add(_panes);
        root.Add(_bar, 0, 1);
        root.Add(_create, 0, 1);
        Content = root;

        Loaded += (_, _) => DrawBar();
        SizeChanged += (_, _) => DrawBar();
        ShowTab(tab);
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        StartupProbe.MarkFirstFrame();
        if (!_benchStarted && ScrollBench.Requested(App.AppId))
        {
            _benchStarted = true;
            ((GamesView)_tabs[0]!).StartBenchmark();
        }
    }

    private void ShowTab(int index)
    {
        if (_tabs[index] is null)
        {
            _tabs[index] = index switch
            {
                0 => new GamesView(_state, mine: false),
                1 => new GamesView(_state, mine: true),
                2 => new ChatsView(_state),
                _ => new ProfileView(_state),
            };
            _panes.Add(_tabs[index]);
        }
        for (var i = 0; i < 4; i++)
        {
            _tabs[i]?.IsVisible = i == index;
            _icons[i].Opacity = i == index ? 1 : 0.2;
        }
        (_tabs[index] as GamesView)?.Refresh();
        _index = index;
        BackgroundColor = index == 2 ? Theme.Background : Theme.Secondary;
        _create.IsVisible = index < 2;
        DrawBar();
    }

    /// <summary>The bar art: 98 pt plus the bottom inset high; the notch variant holds the + button on the two games tabs.</summary>
    private void DrawBar()
    {
        _bar.HeightRequest = 98 * Ui.R + Ui.BottomInset(this);
        var art =
            $"images/tab_bar_{(Theme.Dark ? "dark" : "light")}{(_index < 2 ? "_notch" : "")}.png";
        if (_art == art)
            return;
        _art = art;
        _shape.Source = Ui.Source(art);
    }
}
