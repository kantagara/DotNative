using FniSlice.Shared;
using FniSlice.Uno.Models;
using FniSlice.Uno.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Windows.ApplicationModel.DataTransfer;
using System.Globalization;

namespace FniSlice.Uno.Pages;

public sealed partial class GameDetailsPage : Page
{
    private GameItem item = null!;

    public GameDetailsPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        item = (GameItem)e.Parameter;
        ShowGame();
    }

    private void ShowGame()
    {
        var game = item.Game;
        var lang = App.Lang;
        var start = game.StartsAt;
        var end = start.AddMinutes(SliceData.DurationMinutes);
        var organizer = SliceData.Organizer(game);

        ChipSport.Text = item.SportName;
        ChipDate.Text = start.ToString("d. MMMM yyyy", CultureInfo.InvariantCulture);
        ChipTime.Text = $"{start:HH:mm} - {end:HH:mm}";
        ChipInitials.Text = SliceData.Initials(organizer);
        ChipOrganizer.Text = organizer;

        SportIconImage.Source = item.SportIcon;
        SportText.Text = item.SportName;
        PlaceText.Text = game.Place;
        TotalPriceText.Text = item.TotalPriceText;
        PerPlayerText.Text = game.Price == 0
            ? Strings.Get("free", lang)
            : Strings.Format("price", lang, (int)game.Price) + " per player";
        PlayersText.Text = item.PlayersText;
        ShowPlayers();
        RefreshSignUp();
    }

    private void ShowPlayers()
    {
        PlayersRow.Children.Clear();
        var names = SliceData.PlayerNames(item.Game).ToList();
        if (item.SignedUp)
            names.Add(SliceData.Me);
        for (var i = 0; i < names.Count; i++)
        {
            var avatar = new Grid
            {
                Width = 56,
                Height = 56,
                Margin = new Thickness(i == 0 ? 0 : -18, 0, 0, 0),
            };
            avatar.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Fill = (Brush)Application.Current.Resources["PlayerAvatarBrush"] });
            avatar.Children.Add(new TextBlock
            {
                Text = SliceData.Initials(names[i]),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                FontFamily = (FontFamily)Application.Current.Resources["RegularFont"],
                FontSize = 17,
                Foreground = (Brush)Application.Current.Resources["TextBrush"],
            });
            PlayersRow.Children.Add(avatar);
        }
    }

    private void RefreshSignUp()
    {
        SignUpButton.IsEnabled = item.SignUpEnabled;
    }

    private void OnBack(object sender, RoutedEventArgs e) => App.RootFrame.GoBack();

    private void OnPlayersOverview(object sender, RoutedEventArgs e) => Toast.Show(Root, "Not part of this demo");

    private async void OnSeeOnMap(object sender, RoutedEventArgs e) =>
        await MapsLauncher.OpenAsync(item.Game.Latitude, item.Game.Longitude, item.Title);

    private void OnSignUp(object sender, RoutedEventArgs e)
    {
        if (item.SignedUp)
            return;
        item.SignedUp = true;
        item.Players++;
        ShowGame();
        Toast.Show(Root, "Signed up");
    }

    private void OnShare(object sender, RoutedEventArgs e)
    {
        var manager = DataTransferManager.GetForCurrentView();
        manager.DataRequested -= OnDataRequested;
        manager.DataRequested += OnDataRequested;
        DataTransferManager.ShowShareUI();
    }

    private void OnDataRequested(DataTransferManager sender, DataRequestedEventArgs args)
    {
        args.Request.Data.Properties.Title = item.Title;
        args.Request.Data.SetText($"{item.Title} - {item.Place}");
    }
}
