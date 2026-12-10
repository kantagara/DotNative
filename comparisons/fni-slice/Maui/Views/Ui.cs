using CommunityToolkit.Maui.Alerts;
using CommunityToolkit.Maui.Core;
using Microsoft.Maui.Controls.Shapes;

namespace FniSlice.Maui.Views;

/// <summary>Icon codepoints (MaterialIcons, same glyphs as the real app) and small control builders.</summary>
public static class Ui
{
	public const string ArrowBack = "";
	public const string ArrowForward = "";
	public const string ChevronDown = "";
	public const string Share = "";
	public const string Search = "";
	public const string Send = "";
	public const string Sort = "";
	public const string Filter = "";
	public const string Clock = "";
	public const string Globe = "";
	public const string Group = "";
	public const string Person = "";
	public const string Place = "";
	public const string Stadium = "\U000F0572";
	public const string Pencil = "";
	public const string Add = "";
	public const string Eye = "";
	public const string EyeOff = "";
	public const string Apple = "\U000F04BE";
	public const string Calendar = "";
	public const string MyCalendar = "";
	public const string Chat = "";

	public static readonly Color PrimaryColor = Color.FromArgb("#3C5EF5");
	public static readonly Color PrimaryDisabled = Color.FromArgb("#1B2140");

	public static Label Icon(string glyph, double size, string themeKey = "TextColor")
	{
		var label = new Label
		{
			Text = glyph,
			FontFamily = "MaterialIcons",
			FontSize = size,
			VerticalTextAlignment = TextAlignment.Center,
		};
		label.SetDynamicResource(Label.TextColorProperty, themeKey);
		return label;
	}

	/// <summary>Rounded rectangle shape for Border.</summary>
	public static RoundRectangle Round(double radius) => new() { CornerRadius = radius };

	public static void OnTap(View view, Action action)
	{
		var tap = new TapGestureRecognizer();
		tap.Tapped += (_, _) => action();
		view.GestureRecognizers.Add(tap);
	}

	/// <summary>Full-width primary button with optional trailing glyph.</summary>
	public static Border Primary(string text, string? glyph, Action tap, double height = 56, double fontSize = 16)
	{
		var row = new HorizontalStackLayout { Spacing = 20, HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center };
		row.Children.Add(new Label { Text = text, FontFamily = "MPLUSRoundedBold", FontSize = fontSize, TextColor = Colors.White, VerticalTextAlignment = TextAlignment.Center });
		if (glyph is not null)
			row.Children.Add(new Label { Text = glyph, FontFamily = "MaterialIcons", FontSize = 24, TextColor = Colors.White, VerticalTextAlignment = TextAlignment.Center });
		var border = new Border
		{
			BackgroundColor = PrimaryColor,
			StrokeThickness = 0,
			HeightRequest = height,
			StrokeShape = Round(24),
			Content = row,
		};
		OnTap(border, tap);
		return border;
	}

	/// <summary>Full-width button on the surface colour (Sign up in the game card).</summary>
	public static Border Surface(string text, string? glyph, Action tap, double height = 56)
	{
		var row = new HorizontalStackLayout { Spacing = 20, HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center };
		var label = new Label { Text = text, FontFamily = "MPLUSRoundedMedium", FontSize = 16, VerticalTextAlignment = TextAlignment.Center };
		label.SetDynamicResource(Label.TextColorProperty, "TextColor");
		row.Children.Add(label);
		if (glyph is not null)
			row.Children.Add(Icon(glyph, 24));
		var border = new Border
		{
			StrokeThickness = 0,
			HeightRequest = height,
			StrokeShape = Round(24),
			Content = row,
		};
		border.SetDynamicResource(Border.BackgroundColorProperty, "Surface");
		OnTap(border, tap);
		return border;
	}

	/// <summary>Round avatar with initials. Fill and text come from the theme unless given.</summary>
	public static Border Avatar(string initials, double size, Color? fill = null, Color? textColor = null, double fontSize = 16)
	{
		var label = new Label
		{
			Text = initials,
			FontFamily = "MPLUSRoundedBold",
			FontSize = fontSize,
			HorizontalTextAlignment = TextAlignment.Center,
			VerticalTextAlignment = TextAlignment.Center,
		};
		if (textColor is null)
			label.SetDynamicResource(Label.TextColorProperty, "AvatarText");
		else
			label.TextColor = textColor;
		var border = new Border
		{
			WidthRequest = size,
			HeightRequest = size,
			StrokeThickness = 0,
			StrokeShape = new RoundRectangle { CornerRadius = size / 2 },
			Content = label,
			HorizontalOptions = LayoutOptions.Center,
			VerticalOptions = LayoutOptions.Center,
		};
		if (fill is null)
			border.SetDynamicResource(Border.BackgroundColorProperty, "AvatarFill");
		else
			border.BackgroundColor = fill;
		return border;
	}

	/// <summary>Pushes onto the app's navigation stack (the root is always a NavigationPage).</summary>
	public static Task PushAsync(Page page) =>
		((NavigationPage)Application.Current!.Windows[0].Page!).Navigation.PushAsync(page);

	public static void Toast(string text) => _ = CommunityToolkit.Maui.Alerts.Toast.Make(text, ToastDuration.Short, 14).Show();

	public static string Initials(string name) => Shared.SliceData.Initials(name);
}
