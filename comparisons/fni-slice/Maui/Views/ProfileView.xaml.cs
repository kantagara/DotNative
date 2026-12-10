using FniSlice.Maui.Services;
using FniSlice.Shared;

namespace FniSlice.Maui.Views;

/// <summary>Profile tab: photo or initials, the list of choices and sign out.</summary>
public partial class ProfileView : ContentView
{
	private readonly AppState _state;
	private readonly Action _openLanguage;
	private Switch? _darkSwitch;

	public ProfileView(AppState state, Action openLanguage)
	{
		InitializeComponent();
		_state = state;
		_openLanguage = openLanguage;

		HelloLabel.Text = $"Hello, {SliceData.FirstName}";
		NicknameLabel.Text = SliceData.Nickname;
		PhoneLabel.Text = SliceData.Phone;
		AvatarInitials.Text = SliceData.ProfileInitials;

		Ui.OnTap(AvatarBox, () => _ = PickPhotoAsync());
		Ui.OnTap(PencilBadge, () => _ = PickPhotoAsync());
		ShowPhoto(state.PhotoPath);

		AddRow("Add or change a sport", () => Ui.Toast("Not part of this demo"));
		AddRow("Edit your information", () => Ui.Toast("Not part of this demo"));
		AddSwitchRow("Dark mode", state.DarkMode);
		AddRow("Language", _openLanguage);
		AddRow("Terms of service", () => Ui.Toast(state.T("not_available")));
		AddRow("Privacy policy", () => Ui.Toast(state.T("not_available")));
		AddRow("Ad privacy settings", () => Ui.Toast("Not part of this demo"));
		AddRow("Sign out", SignOut);
	}

	private void AddRow(string title, Action tap)
	{
		var row = RowLayout(title, new Label { Text = Ui.ArrowForward, FontFamily = "MaterialIcons", FontSize = 24, VerticalOptions = LayoutOptions.Center });
		Ui.OnTap(row, tap);
		Rows.Children.Add(row);
	}

	private void AddSwitchRow(string title, bool on)
	{
		_darkSwitch = new Switch { IsToggled = on, OnColor = Ui.PrimaryColor, VerticalOptions = LayoutOptions.Center };
		_darkSwitch.Toggled += (_, e) =>
		{
			_state.SetDarkMode(e.Value);
			((App)Application.Current!).ApplyTheme(e.Value);
		};
		Rows.Children.Add(RowLayout(title, _darkSwitch));
	}

	/// <summary>One settings row: title, trailing control, and a thin divider underneath.</summary>
	private static VerticalStackLayout RowLayout(string title, View trailing)
	{
		var grid = new Grid
		{
			ColumnDefinitions = new ColumnDefinitionCollection { new(GridLength.Star), new(GridLength.Auto) },
			Padding = new Thickness(0, 16),
		};
		grid.Children.Add(new Label { Text = title, FontSize = 19, VerticalTextAlignment = TextAlignment.Center });
		grid.Children.Add(trailing);
		Grid.SetColumn(trailing, 1);

		var divider = new BoxView { HeightRequest = 1 };
		divider.SetDynamicResource(BoxView.ColorProperty, "Divider");

		var row = new VerticalStackLayout { Spacing = 0 };
		row.Children.Add(grid);
		row.Children.Add(divider);
		return row;
	}

	private async Task PickPhotoAsync()
	{
		try
		{
			var photo = await MediaPicker.Default.PickPhotoAsync();
			if (photo is null)
				return;
			_state.PhotoPath = photo.FullPath;
			ShowPhoto(photo.FullPath);
		}
		catch (Exception)
		{
			// The user cancelled or the picker is unavailable; keep the current avatar.
		}
	}

	private void ShowPhoto(string? path)
	{
		if (string.IsNullOrEmpty(path))
		{
			AvatarPhoto.IsVisible = false;
			return;
		}
		AvatarPhoto.Source = ImageSource.FromFile(path);
		AvatarPhoto.IsVisible = true;
	}

	private void SignOut()
	{
		_state.Secure.Remove(AppState.TokenKey);
		((App)Application.Current!).ReplaceRoot(new LandingPage(_state));
	}
}
