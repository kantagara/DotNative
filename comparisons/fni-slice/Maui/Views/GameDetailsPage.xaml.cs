using FniSlice.Maui.Services;
using FniSlice.Shared;

namespace FniSlice.Maui.Views;

/// <summary>Game details: summary chip over the map image, the details card and Sign up.</summary>
public partial class GameDetailsPage : ContentPage
{
	private readonly AppState _state;
	private readonly Game _game;
	private readonly Action _changed;

	public GameDetailsPage(AppState state, Game game, Action changed)
	{
		InitializeComponent();
		NavigationPage.SetHasNavigationBar(this, false);
		_state = state;
		_game = game;
		_changed = changed;

		Ui.OnTap(BackIcon, () => _ = Navigation.PopAsync());
		Ui.OnTap(ShareIcon, () => _ = ShareAsync());
		Ui.OnTap(SeeOnMap, () => _ = OpenMapAsync());
		Ui.OnTap(PlayersOverview, () => Ui.Toast("Not part of this demo"));
		Ui.OnTap(SignUpButton, SignUp);

		Fill();
	}

	private void Fill()
	{
		var sport = FniFormat.SportName(_game.SportId, _state.Lang);
		var organizer = SliceData.Organizer(_game);

		ChipSport.Text = sport;
		ChipDate.Text = FniFormat.LongDate(_game.StartsAt);
		ChipTime.Text = FniFormat.TimeRange(_game);
		ChipAvatarText.Text = Ui.Initials(organizer);
		ChipOrganizer.Text = organizer;

		SportIcon.Source = FniFormat.SportImage(_game.SportId);
		SportValue.Text = sport;
		PlaceValue.Text = _game.Place;

		var signed = _state.SignedUp.Contains(_game.Id);
		TotalPriceValue.Text = _game.Price == 0 ? Strings.Get("free", _state.Lang) : FniFormat.Money(SliceData.TotalPrice(_game));
		PerPlayerValue.Text = _game.Price == 0 ? "" : $"{FniFormat.Money(SliceData.PerPlayerPrice(_game))} per player";
		PlayersValue.Text = FniFormat.PlayersText(_game, signed);

		// Player avatars overlap; each one is 36 pt further right than the previous.
		PlayerAvatars.Children.Clear();
		var names = SliceData.PlayerNames(_game);
		for (var i = 0; i < names.Count; i++)
		{
			var avatar = Ui.Avatar(Ui.Initials(names[i]), 56, fill: Color.FromArgb("#803C5EF5"), textColor: Colors.White, fontSize: 18);
			avatar.Margin = new Thickness(i * 36, 0, 0, 0);
			avatar.HorizontalOptions = LayoutOptions.Start;
			PlayerAvatars.Children.Add(avatar);
		}
	}

	private void SignUp()
	{
		_state.SignedUp.Add(_game.Id);
		Ui.Toast("Signed up");
		Fill();
		_changed();
	}

	private async Task ShareAsync()
	{
		var text = $"{SliceData.Organizer(_game)}: {FniFormat.SportName(_game.SportId, _state.Lang)}, {FniFormat.LongDate(_game.StartsAt)} {FniFormat.TimeRange(_game)}, {_game.Place}";
		await Share.Default.RequestAsync(new ShareTextRequest { Text = text, Title = FniFormat.SportName(_game.SportId, _state.Lang) });
	}

	private async Task OpenMapAsync()
	{
		await Map.Default.OpenAsync(new Location(_game.Latitude, _game.Longitude), new MapLaunchOptions { Name = _game.Place });
	}
}
