using FniSlice.Maui.Services;
using FniSlice.Shared;

namespace FniSlice.Maui.Views;

/// <summary>One game card, with every string and image path the card template binds to.</summary>
public sealed record GameRow(Game Game, bool SignedUp, string Lang)
{
	public string Weekday => FniFormat.Weekday(Game);
	public string ShortDate => FniFormat.ShortDate(Game.StartsAt);
	public string Time => FniFormat.Time(Game.StartsAt);
	public string Sport => FniFormat.SportName(Game.SportId, Lang);
	public string SportImage => FniFormat.SportImage(Game.SportId);
	public string Thumbnail => FniFormat.Thumbnail(Game.SportId);
	public string Place => Game.Place;
	public string Players => FniFormat.PlayersText(Game, SignedUp);
	public string Duration => $"{SliceData.DurationMinutes / 60}hr";
	public string TotalPrice => Game.Price == 0 ? Strings.Get("free", Lang) : FniFormat.Money(SliceData.TotalPrice(Game));
	public string PerPlayerPrice => Game.Price == 0 ? Strings.Get("free", Lang) : FniFormat.Money(SliceData.PerPlayerPrice(Game));
}
