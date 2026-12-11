using FniSlice.Shared;
using FniSlice.Uno.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;

namespace FniSlice.Uno.Pages;

public sealed partial class GameDetailsPage : Page
{
    private GameItem item = null!;

    public GameDetailsPage()
    {
        InitializeComponent();
        BackIcon.Text = OperatingSystem.IsIOS() ? "" : "";
        PlayersIcon.Source = CountIcon.Source = PriceIcon.Source = L.InkTint("icon/players.png");
        SportIcon.Source = L.InkTint("icon/ball.png");
        WhereIcon.Source = L.InkTint("icon/map_pin.png");
        FieldIcon.Source = L.InkTint("icon/football_field.png");
        SignUpArrow.Source = L.WhiteTint("icons/arrow_right.png");
        DetailsTitle.Text = L.Get("details");
        PlayersTitle.Text = L.Get("whoArePlayers");
        PlayersLink.Text = L.Get("playersView");
        SportTitle.Text = L.Get("sportQuestion");
        WhereTitle.Text = L.Get("where");
        MapLink.Text = L.Get("seeOnMap");
        FieldTitle.Text = L.Get("fieldType");
        PriceTitle.Text = L.Get("totalPrice");
        CountTitle.Text = L.Get("numberOfPlayers");
        CommentTitle.Text = L.Get("comment");
        SignUpText.Text = L.Get("signInAppointment");
        ApplyInsets();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        item = (GameItem)e.Parameter;
        Fill();
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => App.InsetsChanged += ApplyInsets;

    private void OnUnloaded(object sender, RoutedEventArgs e) => App.InsetsChanged -= ApplyInsets;

    private void ApplyInsets() => Safe.Padding = new Thickness(0, App.Top, 0, App.Bottom);

    private void Fill()
    {
        var game = item.Game;
        var organizer = SliceData.Organizer(game);
        ChipSport.Text = SportValue.Text = item.SportName;
        ChipDate.Text = game.StartsAt.ToString("d. MMMM yyyy", L.Culture);
        ChipTime.Text =
            L.Clock(game.StartsAt)
            + " - "
            + L.Clock(game.StartsAt.AddMinutes(SliceData.DurationMinutes));
        FieldValue.Text = L.TerrainVenue(game);
        OrganizerInitials.Text = SliceData.Initials(organizer);
        OrganizerName.Text = organizer;
        WhereValue.Text = game.Place;
        PriceValue.Text = item.TotalPriceText;
        PerPlayerValue.Text = $"{item.PerPlayerText} {L.Get("pricePerPlayer")}";
        CountValue.Text = item.PlayersText;
        CommentValue.Text = game.Description;
        SignUpButton.Visibility = item.SignedUp ? Visibility.Collapsed : Visibility.Visible;

        // Up to four overlapping avatars, 35 apart, then "+ N".
        var names = SliceStore.PlayerNames(game);
        Avatars.Children.Clear();
        for (var i = 0; i < Math.Min(4, names.Count); i++)
            Avatars.Children.Add(Avatar(SliceData.Initials(names[i]), i * 35));
        if (names.Count > 4)
            Avatars.Children.Add(Avatar("+ " + (names.Count - 4), 140));
    }

    private static Grid Avatar(string text, double left)
    {
        var avatar = new Grid { Width = 50, Height = 50 };
        avatar.Children.Add(new Ellipse { Fill = App.Brush("PlayerBrush") });
        avatar.Children.Add(
            new TextBlock
            {
                Text = text,
                FontFamily = (FontFamily)Application.Current.Resources["MediumFont"],
                FontSize = 18,
                Foreground = App.Brush("MutedBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            }
        );
        Canvas.SetLeft(avatar, left);
        return avatar;
    }

    private void OnBack(object sender, RoutedEventArgs e) => App.RootFrame.GoBack();

    private void OnNotPart(object sender, RoutedEventArgs e) => App.NotInDemo();

    private void OnSignUp(object sender, RoutedEventArgs e)
    {
        item.SignUp();
        Fill();
    }
}
