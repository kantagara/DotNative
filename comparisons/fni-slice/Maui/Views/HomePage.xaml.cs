using FniSlice.Maui.Services;
using FniSlice.Shared;
using Microsoft.Maui.Controls.Shapes;

namespace FniSlice.Maui.Views;

/// <summary>Signed-in host: Games, My games, Chats and Profile in one page, with the bottom tab bar.</summary>
public partial class HomePage : ContentPage
{
	private readonly AppState _state;
	private readonly GamesView _games;
	private readonly GamesView _mine;
	private readonly ChatsView _chats;
	private readonly ProfileView _profile;
	private bool _benchStarted;
	private bool _notched = true;

	// Tab bar geometry: 84 pt high, 32 pt top corners, and on Home a 36 pt semicircle notch at the top centre.
	private const double TabBarHeight = 84;
	private const double TabCorner = 32;
	private const double NotchRadius = 42;

	public HomePage(AppState state, bool startOnGames)
	{
		InitializeComponent();
		NavigationPage.SetHasNavigationBar(this, false);
		_state = state;

		_games = new GamesView(state, mine: false);
		_mine = new GamesView(state, mine: true);
		_chats = new ChatsView(state);
		var languages = new LanguageCard(state) { IsVisible = false };
		languages.Applied += () => languages.IsVisible = false;
		Grid.SetRowSpan(languages, 2);
		RootGrid.Children.Add(languages);
		_profile = new ProfileView(state, openLanguage: () => languages.IsVisible = true);

		foreach (var view in new View[] { _games, _mine, _chats, _profile })
		{
			view.IsVisible = false;
			Panes.Children.Add(view);
		}

		Ui.OnTap(GamesTab, () => ShowTab(0));
		Ui.OnTap(MineTab, () => ShowTab(1));
		Ui.OnTap(ChatsTab, () => ShowTab(2));
		Ui.OnTap(ProfileTab, () => ShowTab(3));
		Ui.OnTap(CreateButton, () => Ui.Toast("Creating games is not part of this demo"));

		ProfileLetter.Text = SliceData.FirstName.Substring(0, 1);
		

		RootGrid.SizeChanged += (_, _) => UpdateTabBarShape();

		ShowTab(startOnGames ? 0 : 2);
	}

	/// <summary>Draws the tab bar: a flat bar with rounded top corners, plus a centred notch on Home.</summary>
	private void UpdateTabBarShape()
	{
		var w = RootGrid.Width;
		if (w <= 0)
			return;

		var figure = new PathFigure { StartPoint = new Point(0, TabCorner), IsClosed = true, IsFilled = true };
		figure.Segments.Add(new ArcSegment { Point = new Point(TabCorner, 0), Size = new Size(TabCorner, TabCorner), SweepDirection = SweepDirection.Clockwise });
		if (_notched)
		{
			var cx = w / 2;
			figure.Segments.Add(new LineSegment { Point = new Point(cx - NotchRadius, 0) });
			figure.Segments.Add(new ArcSegment { Point = new Point(cx + NotchRadius, 0), Size = new Size(NotchRadius, NotchRadius), SweepDirection = SweepDirection.CounterClockwise });
		}
		figure.Segments.Add(new LineSegment { Point = new Point(w - TabCorner, 0) });
		figure.Segments.Add(new ArcSegment { Point = new Point(w, TabCorner), Size = new Size(TabCorner, TabCorner), SweepDirection = SweepDirection.Clockwise });
		figure.Segments.Add(new LineSegment { Point = new Point(w, TabBarHeight) });
		figure.Segments.Add(new LineSegment { Point = new Point(0, TabBarHeight) });

		TabBarShape.Data = new PathGeometry { Figures = { figure } };
	}

	protected override void OnAppearing()
	{
		base.OnAppearing();
		StartupProbe.MarkFirstFrame();
		if (!_benchStarted && ScrollBench.Requested(App.AppId))
		{
			_benchStarted = true;
			_games.StartBenchmark();
		}
	}

	private void ShowTab(int index)
	{
		var views = new View[] { _games, _mine, _chats, _profile };
		for (var i = 0; i < views.Length; i++)
			views[i].IsVisible = i == index;

		if (index == 0)
			_games.Refresh();
		if (index == 1)
			_mine.Refresh();

		// Only Home (games) has the + button and the notch; Chats and Profile get a flat bar.
		_notched = index == 0;
		CreateButton.IsVisible = _notched;
		UpdateTabBarShape();

		SetIconColor(GamesTab, index == 0);
		SetIconColor(MineTab, index == 1);
		SetIconColor(ChatsTab, index == 2);

		// The profile tab shows the letter in a filled circle when selected.
		ProfileTab.SetDynamicResource(Border.BackgroundColorProperty, index == 3 ? "AvatarFill" : "Surface");
		ProfileLetter.SetDynamicResource(Label.TextColorProperty, index == 3 ? "AvatarText" : "MutedText");
	}

	private static void SetIconColor(Label label, bool selected) =>
		label.SetDynamicResource(Label.TextColorProperty, selected ? "TextColor" : "MutedText");
}
