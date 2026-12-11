using FniSlice.Maui.Services;
using FniSlice.Shared;

namespace FniSlice.Maui.Views;

/// <summary>Profile tab (HomeProfile.cs, ProfileOverview): initials, the list of choices and sign out.</summary>
public sealed class ProfileView : ScrollView
{
    /// <summary>The language row is open (kept while the page is rebuilt for the new language).</summary>
    private static bool _languages;

    private readonly AppState _state;

    public ProfileView(AppState state)
    {
        _state = state;
        var (w, h, r) = (Ui.W, Ui.H, Ui.R);
        var dark = Theme.Dark;

        var face = Ui.Box(
            Ui.Text(SliceData.ProfileInitials, 24 * r, "Bold", Colors.White, TextAlignment.Center),
            Theme.Primary,
            14 * r
        );
        var edit = Ui.Box(
            Ui.Img(
                "icons/edit.png",
                14 * r,
                14 * r,
                tint: dark ? Color.FromRgb(38, 38, 38) : Color.FromRgb(217, 217, 217)
            ),
            dark ? Color.FromRgb(217, 217, 217) : Color.FromRgb(38, 38, 38),
            7 * r
        );
        edit.WidthRequest = edit.HeightRequest = 40 * r;
        edit.HorizontalOptions = edit.VerticalOptions = LayoutOptions.End;
        var avatar = new Grid
        {
            WidthRequest = 100 * r,
            HeightRequest = 100 * r,
            Children = { face, edit },
        };
        Ui.OnTap(edit, () => Ui.NotInDemo(state));

        var who = new VerticalStackLayout
        {
            VerticalOptions = LayoutOptions.Center,
            Children =
            {
                Ui.Text($"{state.T("hello")}, {SliceData.FirstName}", 24 * r, "Bold"),
                Ui.Text(SliceData.Nickname, 12 * r, "Medium"),
                Ui.Text(SliceData.Phone, 12 * r, "Medium"),
            },
        };
        var head = new HorizontalStackLayout { Spacing = 21 * w, Children = { avatar, who } };

        var choose = Ui.Text(state.T("choose"), 20 * r, "Bold");
        choose.Margin = new Thickness(0, 24 * r, 0, 16 * h);

        // The switch is drawn like the real one: a white knob in a pill.
        var knob = new BoxView
        {
            Color = Colors.White,
            CornerRadius = 14 * r,
            WidthRequest = 28 * r,
            HeightRequest = 28 * r,
        };
        knob.HorizontalOptions = LayoutOptions.Start;
        knob.VerticalOptions = LayoutOptions.Start;
        knob.Margin = new Thickness((dark ? 24 : 2) * r, 2 * r, 0, 0);
        var toggle = Ui.Box(
            new Grid { Children = { knob } },
            dark ? Theme.Primary : Color.FromRgb(120, 120, 128),
            16 * r
        );
        toggle.WidthRequest = 54 * r;
        toggle.HeightRequest = 32 * r;
        Ui.OnTap(
            toggle,
            () =>
            {
                state.SetDarkMode(!dark);
                ((App)Application.Current!).ApplyTheme(!dark);
                Reload();
            }
        );

        var rows = new VerticalStackLayout
        {
            Padding = new Thickness(16 * w, 24 * h, 16 * w, 24 * r),
            Children =
            {
                head,
                choose,
                Row(state.T("addOrChangeSport"), "Medium", Arrow(), () => Ui.NotInDemo(state)),
                Row(state.T("editProfile"), "Medium", Arrow(), () => Ui.NotInDemo(state)),
                Row(state.T("darkMode"), "Regular", toggle, null),
                Row(
                    state.T("language"),
                    "Medium",
                    Arrow(),
                    () =>
                    {
                        _languages = !_languages;
                        Reload();
                    }
                ),
            },
        };
        if (_languages)
        {
            var flags = new Grid
            {
                ColumnDefinitions = { new(), new(), new() },
                Padding = new Thickness(0, 16 * r),
            };
            flags.Add(Language("Srpski", "sr", "serbia"));
            flags.Add(Language("English", "en", "uk"), 1);
            flags.Add(Language("Русский", "ru", "ru"), 2);
            rows.Add(flags);
        }
        rows.Add(Row(state.T("termsOfService"), "Medium", Arrow(), () => Ui.NotInDemo(state)));
        rows.Add(Row(state.T("privacyPolicyLabel"), "Medium", Arrow(), () => Ui.NotInDemo(state)));
        rows.Add(
            Row(state.T("adPlacementPrivacyOptions"), "Medium", Arrow(), () => Ui.NotInDemo(state))
        );
        rows.Add(
            Row(
                state.T("signOut"),
                "Medium",
                Arrow(),
                () =>
                {
                    _languages = false;
                    state.Session.Remove(AppState.TokenKey);
                    ((App)Application.Current!).ReplaceRoot(new LandingPage(state));
                }
            )
        );
        Content = rows;
    }

    /// <summary>Language and theme change every tab and the bar: Home is rebuilt on the Profile tab.</summary>
    private void Reload() => ((App)Application.Current!).ReplaceRoot(new HomePage(_state, 3));

    private static View Arrow() =>
        Ui.Img("icons/arrow_right.png", 20 * Ui.R, 20 * Ui.R, tint: Theme.Ink);

    /// <summary>One row: title, trailing control and the thin line under it (ProfileMenuRow).</summary>
    private static View Row(string title, string face, View trailing, Action? tap)
    {
        var row = new Grid
        {
            ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) },
            RowDefinitions = { new(GridLength.Star), new(0.5) },
            MinimumHeightRequest = 56 * Ui.R,
            BackgroundColor = Colors.Transparent,
        };
        trailing.VerticalOptions = LayoutOptions.Center;
        row.Add(Ui.Text(title, 16 * Ui.R, face));
        row.Add(trailing, 1);
        var line = new BoxView { Color = Color.FromRgb(137, 137, 137) };
        row.Add(line, 0, 1);
        Grid.SetColumnSpan(line, 2);
        return tap is null ? row : Ui.OnTap(row, tap);
    }

    private View Language(string name, string code, string flag)
    {
        var r = Ui.R;
        var column = new VerticalStackLayout
        {
            Spacing = 8 * r,
            Children =
            {
                Ui.Img($"flags/{flag}.png", 40 * r, 40 * r, Aspect.AspectFill, 20 * r),
                Ui.Text(name, 12 * r, align: TextAlignment.Center),
            },
        };
        var box = Ui.Box(
            column,
            _state.Lang == code ? Theme.Primary.WithAlpha(24 / 255f) : Colors.Transparent,
            12 * r,
            8 * r
        );
        box.HorizontalOptions = LayoutOptions.Center;
        return Ui.OnTap(
            box,
            () =>
            {
                _state.SetLanguage(code);
                Reload();
            }
        );
    }
}
