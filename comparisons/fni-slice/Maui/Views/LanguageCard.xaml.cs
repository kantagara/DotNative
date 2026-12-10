using FniSlice.Maui.Services;
using Microsoft.Maui.Controls.Shapes;

namespace FniSlice.Maui.Views;

/// <summary>The language card from the real app: three flag buttons and Apply. Used on first launch and from Profile.</summary>
public partial class LanguageCard : Grid
{
	private static readonly (string Name, string Code, string Flag)[] Languages =
	{
		("Srpski", "sr", "serbia"),
		("English", "en", "uk"),
		("Русский", "ru", "ru"),
	};

	private readonly AppState _state;
	private readonly List<(Border Ring, string Code)> _choices = new();
	private string _selected;

	public LanguageCard(AppState state)
	{
		InitializeComponent();
		_state = state;
		_selected = state.LanguageChosen ? state.Lang : "en";

		foreach (var (name, code, flag) in Languages)
		{
			var image = new Image { Source = $"flags/{flag}.png", Aspect = Aspect.AspectFill, WidthRequest = 46, HeightRequest = 46 };
			var ring = new Border
			{
				StrokeThickness = 2,
				Padding = 0,
				WidthRequest = 50,
				HeightRequest = 50,
				StrokeShape = new RoundRectangle { CornerRadius = 25 },
				Content = new Border
				{
					StrokeThickness = 0,
					WidthRequest = 46,
					HeightRequest = 46,
					StrokeShape = new RoundRectangle { CornerRadius = 23 },
					Content = image,
				},
			};
			_choices.Add((ring, code));
			Ui.OnTap(ring, () => Select(code));

			var label = new Label { Text = name, FontSize = 14, HorizontalTextAlignment = TextAlignment.Center };
			FlagRow.Children.Add(new VerticalStackLayout
			{
				Spacing = 8,
				Children = { ring, label },
			});
		}

		Select(_selected);
		Ui.OnTap(ApplyButton, Apply);
	}

	/// <summary>Raised after Apply stores the language.</summary>
	public event Action? Applied;

	private void Select(string code)
	{
		_selected = code;
		foreach (var (ring, c) in _choices)
			ring.Stroke = c == code ? Ui.PrimaryColor : Colors.Transparent;
	}

	private void Apply()
	{
		_state.SetLanguage(_selected);
		Applied?.Invoke();
	}
}
