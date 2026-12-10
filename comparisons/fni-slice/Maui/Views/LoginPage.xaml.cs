using FniSlice.Maui.Services;
using FniSlice.Shared;

namespace FniSlice.Maui.Views;

/// <summary>Sign-in form. Success stores the session token and opens Home.</summary>
public partial class LoginPage : ContentPage
{
	private readonly AppState _state;
	private bool _showPassword;

	public LoginPage(AppState state)
	{
		InitializeComponent();
		NavigationPage.SetHasNavigationBar(this, false);
		_state = state;

		Ui.OnTap(BackIcon, () => _ = Navigation.PopAsync());
		Ui.OnTap(EyeIcon, TogglePassword);
		Ui.OnTap(SignInButton, () => _ = SignInAsync());
		Ui.OnTap(ForgotLink, () => Ui.Toast("Not part of this demo"));
		Ui.OnTap(GoogleButton, () => Ui.Toast("Not part of this demo"));
		Ui.OnTap(AppleButton, () => Ui.Toast("Not part of this demo"));

		EmailEntry.TextChanged += (_, _) => UpdateSignIn();
		PasswordEntry.TextChanged += (_, _) => UpdateSignIn();
		EmailEntry.Completed += (_, _) => PasswordEntry.Focus();
		PasswordEntry.Completed += (_, _) => _ = SignInAsync();

		BuildAvatarStrip();
		_showPassword = true;
		TogglePassword(); // starts hidden, like the real screen
		UpdateSignIn();
	}

	protected override void OnAppearing()
	{
		base.OnAppearing();
		StartupProbe.MarkFirstFrame();
	}

	/// <summary>Five round images with the logo in the middle, overlapping as in the real screen.</summary>
	private void BuildAvatarStrip()
	{
		void Place(View view, double left, double top, double size)
		{
			AbsoluteLayout.SetLayoutBounds(view, new Rect(left, top, size, size));
			AvatarStrip.Children.Add(view);
		}

		Place(Circle("images/landing_circle_1.png", 56), 26, 28, 56);
		Place(Circle("images/landing_circle_2.png", 106), 70, 0, 106);
		Place(new Image { Source = "images/logo.png", Aspect = Aspect.AspectFit }, 146, 0, 112);
		Place(Circle("images/landing_circle_3.png", 106), 224, 0, 106);
		Place(Circle("images/landing_circle_4.png", 56), 322, 28, 56);
	}

	private static Image Circle(string source, double size) =>
		new()
		{
			Source = source,
			Aspect = Aspect.AspectFill,
			WidthRequest = size,
			HeightRequest = size,
			Clip = new Microsoft.Maui.Controls.Shapes.EllipseGeometry
			{
				Center = new Point(size / 2, size / 2),
				RadiusX = size / 2,
				RadiusY = size / 2,
			},
		};

	private void TogglePassword()
	{
		_showPassword = !_showPassword;
		PasswordEntry.IsPassword = !_showPassword;
		EyeIcon.Text = _showPassword ? Ui.Eye : Ui.EyeOff;
	}

	private void UpdateSignIn()
	{
		var ready = EmailEntry.Text?.Length > 0 && PasswordEntry.Text?.Length > 0;
		SignInButton.BackgroundColor = ready ? Ui.PrimaryColor : Ui.PrimaryDisabled;
		SignInButton.IsEnabled = ready;
	}

	private async Task SignInAsync()
	{
		if (!SignInButton.IsEnabled)
			return;
		SignInButton.IsEnabled = false;
		ErrorLabel.IsVisible = false;
		try
		{
			var token = await _state.Auth.SignInAsync(EmailEntry.Text ?? "", PasswordEntry.Text ?? "");
			await _state.Secure.SetAsync(AppState.TokenKey, token);
			((App)Application.Current!).ReplaceRoot(new HomePage(_state, startOnGames: true));
		}
		catch (AuthException)
		{
			ErrorLabel.Text = _state.T("login_failed");
			ErrorLabel.IsVisible = true;
			SignInButton.IsEnabled = true;
		}
	}
}
