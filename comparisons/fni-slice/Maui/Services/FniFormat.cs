using System.Globalization;
using FniSlice.Shared;

namespace FniSlice.Maui.Services;

/// <summary>Formatting and mapping helpers shared by the screens.</summary>
public static class FniFormat
{
	/// <summary>Reference point for the "Closest location" sort (fixtures are around Belgrade).</summary>
	public const double RefLatitude = 44.8125;
	public const double RefLongitude = 20.4612;

	public static readonly CultureInfo En = CultureInfo.GetCultureInfo("en-US");

	public static double DistanceKm(Game game)
	{
		const double r = 6371;
		var dLat = (game.Latitude - RefLatitude) * Math.PI / 180;
		var dLon = (game.Longitude - RefLongitude) * Math.PI / 180;
		var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
			+ Math.Cos(RefLatitude * Math.PI / 180) * Math.Cos(game.Latitude * Math.PI / 180)
			* Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
		return 2 * r * Math.Asin(Math.Min(1, Math.Sqrt(a)));
	}

	/// <summary>Thumbnail per sport, the same mapping as HomeGameCard.Thumbnail() in the real app.</summary>
	public static string Thumbnail(string sportId) => sportId switch
	{
		"football" => "thumbnails/football_one.jpeg",
		"basketball" => "thumbnails/basketball_parquete_one.jpeg",
		"tennis" => "thumbnails/tennis_outdoor_grass_one.jpeg",
		"table_tennis" => "thumbnails/table_tennis.jpeg",
		"badminton" => "thumbnails/badmintonOutdoorOne.jpeg",
		"volleyball" => "thumbnails/volleyball_concrete_one.jpeg",
		"padel" => "thumbnails/padelOutdoor.jpeg",
		"handball" => "thumbnails/handballOutdoorOne.jpeg",
		"running" => "thumbnails/running_1.jpeg",
		"cycling" => "thumbnails/cycling_1.jpeg",
		"hiking" => "thumbnails/hiking_1.jpeg",
		"swimming" => "thumbnails/swimming_1.jpeg",
		_ => "thumbnails/football_one.jpeg",
	};

	public static string SportImage(string sportId) => "sports/" + sportId + ".png";

	public static string SportName(string sportId, string lang) => Strings.SportName(sportId, lang);

	public static string Weekday(Game game) =>
		game.StartsAt.ToString("dddd", En).ToUpperInvariant();

	/// <summary>"5.01." as in the real app's card.</summary>
	public static string ShortDate(DateTime d) => $"{d.Day}.{d.Month:00}.";

	public static string Time(DateTime d) => d.ToString("HH:mm", En);

	/// <summary>"11. December 2026".</summary>
	public static string LongDate(DateTime d) => $"{d.Day}. {d.ToString("MMMM yyyy", En)}";

	public static string TimeRange(Game game) =>
		$"{Time(game.StartsAt)} - {Time(game.StartsAt.AddMinutes(SliceData.DurationMinutes))}";

	/// <summary>Players and missing count as shown on the card: "8 (4 missing)".</summary>
	public static string PlayersText(Game game, bool signedUp)
	{
		var players = game.Players + (signedUp ? 1 : 0);
		var missing = Math.Max(0, SliceData.Missing(game) - (signedUp ? 1 : 0));
		return $"{players} ({missing} missing)";
	}

	public static string MissingCount(Game game, bool signedUp) =>
		Math.Max(0, SliceData.Missing(game) - (signedUp ? 1 : 0)).ToString(En);

	public static string PlayersCount(Game game, bool signedUp) =>
		(game.Players + (signedUp ? 1 : 0)).ToString(En);

	public static string Money(decimal amount) => $"{amount:0} RSD";

	public static string ChatTime(DateTime d) => d.ToString("dd.MM HH:mm", En);
}
