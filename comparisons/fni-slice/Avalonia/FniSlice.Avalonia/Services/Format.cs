using System.Globalization;
using FniSlice.Shared;

namespace FniSlice.Avalonia.Services;

/// <summary>The real screens' formatting of dates, prices, durations and names (HomeGameCard.cs, GameDetailsScreen.cs).</summary>
public static class Format
{
    private static Loc Text => Loc.Instance;

    public static CultureInfo Culture =>
        CultureInfo.GetCultureInfo(
            Text.Lang switch
            {
                "en" => "en-GB",
                "ru" => "ru-RU",
                _ => "sr-Latn-RS",
            }
        );

    public static string SportName(string sportId) => Text[SliceData.SportTextKey(sportId)];

    public static string Price(decimal amount) =>
        amount.ToString("0.##", CultureInfo.InvariantCulture) + " RSD";

    public static string Clock(DateTime time) =>
        time.ToString("HH:mm", CultureInfo.InvariantCulture);

    public static string Duration(int minutes)
    {
        var hours = minutes / 60;
        var rest = minutes % 60;
        if (hours > 0 && rest > 0)
            return $"{hours}:{rest:00}";
        return hours > 0 ? hours + Text["hour"] : rest + Text["minutes"];
    }

    /// <summary>"8 (4 missing)": all places and how many are still free.</summary>
    public static string Players(Game game, int missing) =>
        $"{game.Capacity} ({missing} {Text["missing"]})";

    public static string Initials(string name) => SliceData.Initials(name);

    /// <summary>"Grass - Outdoor".</summary>
    public static string Field(Game game) =>
        $"{Text[SliceData.Terrain(game)]} - {Text[SliceData.Venue(game)]}";
}
