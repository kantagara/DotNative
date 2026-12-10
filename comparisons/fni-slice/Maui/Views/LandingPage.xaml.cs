using System.Diagnostics;
using FniSlice.Maui.Services;
using FniSlice.Shared;
using Microsoft.Maui.Controls.Shapes;

namespace FniSlice.Maui.Views;

/// <summary>
/// Landing: two dashed orbits with six round images turning slowly (OrbitMotion in the real app),
/// title, sign-in button and the register line. Shows the language card on first launch.
/// </summary>
public partial class LandingPage : ContentPage
{
	private readonly AppState _state;
	private readonly List<(View View, double Radius, double Speed, double Phase, double Size)> _orbiters = new();
	private readonly Stopwatch _clock = Stopwatch.StartNew();
	private IDispatcherTimer? _timer;
	private double _lastSeconds;
	private double _time;
	private bool _startupMarked;

	public LandingPage(AppState state)
	{
		InitializeComponent();
		_state = state;

		BuildOrbit();
		Ui.OnTap(SignInButton, () => Navigation.PushAsync(new LoginPage(_state)));
		Ui.OnTap(RegisterLink, () => Ui.Toast("Registration is not part of this demo"));

		// The language card is created in code: its constructor needs the app state.
		var languages = new LanguageCard(state) { IsVisible = !state.LanguageChosen };
		languages.Applied += () => languages.IsVisible = false;
		RootGrid.Children.Add(languages);
	}

	private void BuildOrbit()
	{
		// Radii and sizes match the real screen's proportions in a 402 pt wide layout.
		foreach (var radius in new[] { 140.0, 200.0 })
		{
			OrbitArea.Children.Add(new Ellipse
			{
				Stroke = Ui.PrimaryColor,
				StrokeThickness = 1.5,
				StrokeDashArray = new DoubleCollection { 5, 5 },
				Opacity = 0.35,
				InputTransparent = true,
			});
			_orbitRadii.Add(radius);
		}

		// Logo in the centre of the orbits, 110 pt wide (positioned in OnTick with the orbit centre).
		_logo = new Image
		{
			Source = "images/logo.png",
			Aspect = Aspect.AspectFit,
			InputTransparent = true,
		};
		OrbitArea.Children.Add(_logo);

		for (var i = 0; i < 6; i++)
		{
			var inner = i % 2 == 0;
			var size = i == 1 || i == 5 ? 110.0 : 84.0;
			var image = new Image
			{
				Source = $"images/landing_circle_{i + 1}.png",
				Aspect = Aspect.AspectFill,
				WidthRequest = size,
				HeightRequest = size,
				InputTransparent = true,
			};
			image.Clip = new EllipseGeometry { Center = new Point(size / 2, size / 2), RadiusX = size / 2, RadiusY = size / 2 };
			OrbitArea.Children.Add(image);
			_orbiters.Add((image, inner ? 140 : 200, inner ? 0.35 : -0.25, i * 1.05, size));
		}
	}

	private readonly List<double> _orbitRadii = new();
	private Image? _logo;

	protected override void OnAppearing()
	{
		base.OnAppearing();
		if (!_startupMarked)
		{
			_startupMarked = true;
			StartupProbe.MarkFirstFrame();
		}
		_timer ??= Dispatcher.CreateTimer();
		_timer.Interval = TimeSpan.FromMilliseconds(16);
		_timer.Tick -= OnTick;
		_timer.Tick += OnTick;
		_lastSeconds = _clock.Elapsed.TotalSeconds;
		_timer.Start();
	}

	protected override void OnDisappearing()
	{
		base.OnDisappearing();
		_timer?.Stop();
	}

	private void OnTick(object? sender, EventArgs e)
	{
		var now = _clock.Elapsed.TotalSeconds;
		_time += now - _lastSeconds;
		_lastSeconds = now;

		var w = OrbitArea.Width;
		var h = OrbitArea.Height;
		if (w <= 0 || h <= 0)
			return;

		var cx = w / 2;
		var cy = 230.0;
		var radii = _orbitRadii;
		for (var i = 0; i < radii.Count; i++)
		{
			var r = radii[i];
			var ring = OrbitArea.Children.OfType<Ellipse>().ElementAt(i);
			AbsoluteLayout.SetLayoutBounds(ring, new Rect(cx - r, cy - r, 2 * r, 2 * r));
		}

		if (_logo is not null)
			AbsoluteLayout.SetLayoutBounds(_logo, new Rect(cx - 55, cy - 55, 110, 110));

		foreach (var (view, radius, speed, phase, size) in _orbiters)
		{
			var angle = phase + _time * speed;
			var x = cx + radius * Math.Cos(angle);
			var y = cy + radius * Math.Sin(angle) * 0.9;
			AbsoluteLayout.SetLayoutBounds(view, new Rect(x - size / 2, y - size / 2, size, size));
		}
	}
}
