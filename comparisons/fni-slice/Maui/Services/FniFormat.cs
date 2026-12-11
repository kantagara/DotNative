using System.Globalization;
using FniSlice.Shared;

namespace FniSlice.Maui.Services;

/// <summary>Formatting and mapping helpers shared by the screens (the same rules as HomeGameCard and GameDetailsScreen).</summary>
public static class FniFormat
{
    public static CultureInfo Culture(string lang) =>
        CultureInfo.GetCultureInfo(
            lang switch
            {
                "en" => "en-GB",
                "ru" => "ru-RU",
                _ => "sr-Latn-RS",
            }
        );

    public static string SportImage(string sportId) =>
        "sports/" + Fixtures.Sports.First(s => s.Id == sportId).Icon;

    /// <summary>The real app's sport name (ARB keys football, tableTennis, eGames, ...).</summary>
    public static string SportName(string sportId, string lang) =>
        Texts.Get(SliceData.SportTextKey(sportId), lang);

    /// <summary>"Parquet - Indoor" (TerrainVenue in HomeGameCard.cs).</summary>
    public static string TerrainVenue(Game game, string lang) =>
        $"{Texts.Get(SliceData.Terrain(game), lang)} - {Texts.Get(SliceData.Venue(game), lang)}";

    public static string Weekday(Game game, string lang) =>
        game.StartsAt.ToString("dddd", Culture(lang)).ToUpper(Culture(lang));

    /// <summary>"5.01." as on the real app's card.</summary>
    public static string ShortDate(DateTime d) => $"{d.Day}.{d.Month:00}.";

    public static string Time(DateTime d) => d.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>"11. December 2026".</summary>
    public static string LongDate(DateTime d, string lang) =>
        d.ToString("d. MMMM yyyy", Culture(lang));

    public static string TimeRange(Game game) =>
        $"{Time(game.StartsAt)} - {Time(game.StartsAt.AddMinutes(SliceData.DurationMinutes))}";

    public static string Duration(string lang) =>
        SliceData.DurationMinutes / 60 + Texts.Get("hour", lang);

    /// <summary>Total players and missing count as on the card: "8 (4 missing)".</summary>
    public static string PlayersText(Game game, string lang) =>
        $"{game.Capacity} ({SliceStore.Missing(game)} {Texts.Get("missing", lang)})";

    public static string Money(decimal amount) => $"{amount:0.##} RSD";

    public static string ChatTime(DateTime d) =>
        d.ToString("dd.MM HH:mm", CultureInfo.InvariantCulture);
}
