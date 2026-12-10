using System.Windows.Input;
using FniSlice.Maui.Services;
using FniSlice.Shared;
#if IOS
using CoreGraphics;
using UIKit;
#endif

namespace FniSlice.Maui.Views;

/// <summary>
/// Game cards on Home. The same view serves "Available games" (all fixtures) and "My games"
/// (only the games the user signed up for). Sort, sport and filter panels change the list.
/// </summary>
public partial class GamesView : ContentView
{
	private static readonly string[] SortLabels =
	{
		"Closest location",
		"Price ascending",
		"Price descending",
		"Earliest in time",
		"Latest in time",
	};

	private readonly AppState _state;
	private readonly bool _mine;
	private string _sport = "";
	private int _sort;
	private decimal? _minPrice;
	private decimal? _maxPrice;
	private double _distance = 100;
	private string _openPanel = "";
	private Entry? _minEntry;
	private Entry? _maxEntry;
	private Slider? _distanceSlider;
	private Label? _distanceValue;

	public GamesView(AppState state, bool mine)
	{
		InitializeComponent();
		_state = state;
		_mine = mine;
		SignUpCommand = new Command<GameRow>(SignUp);

		SportButton.GestureRecognizers.Add(TapOf(() => TogglePanel("sport")));
		SortButton.GestureRecognizers.Add(TapOf(() => TogglePanel("sort")));
		// Sort is the swap_vert glyph (U+E627); the tap is attached in code above.
		FilterButton.GestureRecognizers.Add(TapOf(() => TogglePanel("filter")));
		GameList.SelectionChanged += OnSelectionChanged;

		SetSportButton();
		Refresh();
	}

	public ICommand SignUpCommand { get; }

	/// <summary>Rebuilds the list from the current sort, sport and filter values.</summary>
	public void Refresh()
	{
		var query = Fixtures.Games.AsEnumerable();
		if (_mine)
			query = query.Where(g => _state.SignedUp.Contains(g.Id));
		if (_sport.Length > 0)
			query = query.Where(g => g.SportId == _sport);
		if (_minPrice is { } min)
			query = query.Where(g => g.Price >= min);
		if (_maxPrice is { } max)
			query = query.Where(g => g.Price <= max);
		query = query.Where(g => FniFormat.DistanceKm(g) <= _distance);
		query = _sort switch
		{
			1 => query.OrderBy(g => g.Price),
			2 => query.OrderByDescending(g => g.Price),
			3 => query.OrderBy(g => g.StartsAt),
			4 => query.OrderByDescending(g => g.StartsAt),
			_ => query.OrderBy(FniFormat.DistanceKm),
		};

		var rows = query.Select(g => new GameRow(g, _state.SignedUp.Contains(g.Id), _state.Lang)).ToList();
		GameList.ItemsSource = rows;
	}

	private void SetSportButton()
	{
		if (_sport.Length == 0)
		{
			SportButtonIcon.Source = "sports/basketball.png";
			SportButtonText.Text = "All sports";
		}
		else
		{
			SportButtonIcon.Source = FniFormat.SportImage(_sport);
			SportButtonText.Text = FniFormat.SportName(_sport, _state.Lang);
		}
	}

	private void TogglePanel(string name)
	{
		if (_openPanel == name)
		{
			_openPanel = "";
			PanelHost.IsVisible = false;
			return;
		}
		_openPanel = name;
		PanelContent.Children.Clear();
		switch (name)
		{
			case "sport": BuildSportPanel(); break;
			case "sort": BuildSortPanel(); break;
			case "filter": BuildFilterPanel(); break;
		}
		PanelHost.IsVisible = true;
	}

	private void ClosePanel()
	{
		_openPanel = "";
		PanelHost.IsVisible = false;
	}

	private void BuildSportPanel()
	{
		var all = new[] { ("", "All sports") }.Concat(Fixtures.Sports.Select(s => (s.Id, FniFormat.SportName(s.Id, _state.Lang))));
		foreach (var (id, name) in all)
		{
			var row = new HorizontalStackLayout { Spacing = 12, Padding = new Thickness(0, 10) };
			row.Children.Add(new Image { Source = FniFormat.SportImage(id.Length == 0 ? "basketball" : id), WidthRequest = 28, HeightRequest = 28 });
			row.Children.Add(new Label { Text = name, FontSize = 18, FontFamily = id == _sport ? "MPLUSRoundedBold" : "MPLUSRoundedRegular", TextColor = id == _sport ? Ui.PrimaryColor : null, VerticalTextAlignment = TextAlignment.Center });
			var sportId = id;
			Ui.OnTap(row, () =>
			{
				_sport = sportId;
				SetSportButton();
				ClosePanel();
				Refresh();
			});
			PanelContent.Children.Add(row);
		}
	}

	private void BuildSortPanel()
	{
		for (var i = 0; i < SortLabels.Length; i++)
		{
			var index = i;
			var label = new Label
			{
				Text = SortLabels[i],
				FontSize = 18,
				Padding = new Thickness(0, 12),
				FontFamily = i == _sort ? "MPLUSRoundedBold" : "MPLUSRoundedRegular",
			};
			// Unselected rows keep the theme text colour; a null TextColor would render black on the dark theme.
			if (i == _sort)
				label.TextColor = Ui.PrimaryColor;
			else
				label.SetDynamicResource(Label.TextColorProperty, "TextColor");
			Ui.OnTap(label, () =>
			{
				_sort = index;
				ClosePanel();
				Refresh();
			});
			PanelContent.Children.Add(label);
		}
	}

	private void BuildFilterPanel()
	{
		PanelContent.Children.Add(new Label { Text = "Filter", FontFamily = "MPLUSRoundedBold", FontSize = 22, Margin = new Thickness(0, 8, 0, 12) });
		_minEntry = PriceEntry(_minPrice);
		_maxEntry = PriceEntry(_maxPrice);
		PanelContent.Children.Add(new Label { Text = "Minimum price per player", FontSize = 16, });
		PanelContent.Children.Add(_minEntry);
		PanelContent.Children.Add(new Label { Text = "Maximum price per player", FontSize = 16, Margin = new Thickness(0, 12, 0, 0) });
		PanelContent.Children.Add(_maxEntry);

		_distanceValue = new Label { Text = ((int)_distance).ToString(), FontSize = 16 };
		_distanceSlider = new Slider { Minimum = 0, Maximum = 200, Value = _distance, Margin = new Thickness(0, 4, 0, 0) };
		_distanceSlider.ValueChanged += (_, e) =>
		{
			_distanceValue.Text = ((int)Math.Round(e.NewValue)).ToString();
		};
		PanelContent.Children.Add(new Label { Text = "Distance (km, 0–200)", FontSize = 16, Margin = new Thickness(0, 12, 0, 0) });
		PanelContent.Children.Add(_distanceValue);
		PanelContent.Children.Add(_distanceSlider);
		PanelContent.Children.Add(new Label
		{
			Text = "The search area is approximate; the server uses a geographic bounding box.",
			FontSize = 13,
			TextColor = Color.FromArgb("#A0A0A0"),
			Margin = new Thickness(0, 8, 0, 8),
		});

		var actions = new HorizontalStackLayout { Spacing = 18, Margin = new Thickness(0, 8, 0, 12) };
		actions.Children.Add(ActionLabel("Apply", () =>
		{
			_minPrice = ParsePrice(_minEntry.Text);
			_maxPrice = ParsePrice(_maxEntry.Text);
			_distance = _distanceSlider.Value;
			ClosePanel();
			Refresh();
		}));
		actions.Children.Add(ActionLabel("Reset", () =>
		{
			_minPrice = null;
			_maxPrice = null;
			_distance = 100;
			ClosePanel();
			Refresh();
		}));
		actions.Children.Add(ActionLabel("Cancel", ClosePanel));
		PanelContent.Children.Add(actions);
	}

	private static Entry PriceEntry(decimal? value) =>
		new()
		{
			Keyboard = Keyboard.Numeric,
			Text = value?.ToString("0"),
			FontSize = 16,
			Margin = new Thickness(0, 4, 0, 0),
		};

	private static decimal? ParsePrice(string? text) =>
		decimal.TryParse(text, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;

	private static Label ActionLabel(string text, Action tap)
	{
		var label = new Label { Text = text, FontSize = 17, Padding = new Thickness(0, 6), VerticalTextAlignment = TextAlignment.Center };
		Ui.OnTap(label, tap);
		return label;
	}

	private static TapGestureRecognizer TapOf(Action action)
	{
		var tap = new TapGestureRecognizer();
		tap.Tapped += (_, _) => action();
		return tap;
	}

	private void SignUp(GameRow? row)
	{
		if (row is null)
			return;
		_state.SignedUp.Add(row.Game.Id);
		Ui.Toast("Signed up");
		Refresh();
	}

	private async void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
	{
		if (e.CurrentSelection.FirstOrDefault() is not GameRow row)
			return;
		GameList.SelectedItem = null;
		await Ui.PushAsync(new GameDetailsPage(_state, row.Game, Refresh));
	}

	/// <summary>Scroll benchmark: scrolls the native list for 10 s and prints FNI_SCROLL (iOS only).</summary>
	public void StartBenchmark()
	{
		Dispatcher.DispatchDelayed(TimeSpan.FromSeconds(1.5), () =>
		{
#if IOS
			// MAUI 10's CollectionView handler wraps the UICollectionView in a container view.
			if (FindCollectionView(GameList.Handler?.PlatformView as UIView) is { } view)
			{
				var max = Math.Max(0, view.ContentSize.Height - view.Bounds.Height);
				ScrollBench.Run(y => view.SetContentOffset(new CGPoint(0, y), false), max);
			}
			else
				Console.WriteLine("FNI_SCROLL error=no UICollectionView");
#endif
		});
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
