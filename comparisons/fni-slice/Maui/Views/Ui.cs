using FniSlice.Maui.Services;
using FniSlice.Shared;
using Microsoft.Maui.Controls.Shapes;
using Microsoft.Maui.Platform;

namespace FniSlice.Maui.Views;

/// <summary>Colours from FniTheme (Light and Dark). Screens read them when they are built.</summary>
public static class Theme
{
    public static bool Dark = true;

    public static readonly Color Primary = Color.FromRgb(60, 94, 245);
    public static readonly Color Warning = Color.FromRgb(238, 109, 109);

    public static Color Background => Dark ? Color.FromRgb(13, 13, 13) : Colors.White;
    public static Color Secondary =>
        Dark ? Color.FromRgb(22, 22, 22) : Color.FromRgb(245, 246, 247);
    public static Color Surface => Dark ? Color.FromRgb(37, 37, 37) : Color.FromRgb(246, 246, 246);
    public static Color Ink => Dark ? Color.FromRgb(217, 217, 217) : Color.FromRgb(38, 38, 38);
    public static Color Muted => Dark ? Color.FromRgb(160, 160, 160) : Color.FromRgb(110, 110, 110);
    public static Color Hint => Dark ? Color.FromRgb(197, 192, 204) : Color.FromRgb(73, 69, 79);

    /// <summary>HomeScreen.Card: the game card (outer) and the boxes on Home (inner).</summary>
    public static Color Card(bool outer) =>
        !Dark ? Colors.White
        : outer ? Background
        : Secondary;
}

/// <summary>An image drawn in one colour (the real app's TintColor), set on the native image view.</summary>
public sealed class TintImage : Image
{
    public Color Tint { get; set; } = Colors.White;

    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();
        Apply();
    }

    protected override void OnPropertyChanged(string? propertyName = null)
    {
        base.OnPropertyChanged(propertyName);
        if (propertyName == nameof(IsLoading))
            Apply();
    }

    private void Apply()
    {
#if ANDROID
        (Handler?.PlatformView as Android.Widget.ImageView)?.SetColorFilter(Tint.ToPlatform());
#elif IOS
        if (Handler?.PlatformView is not UIKit.UIImageView view)
            return;
        view.TintColor = Tint.ToPlatform();
        if (view.Image is { RenderingMode: not UIKit.UIImageRenderingMode.AlwaysTemplate } image)
            view.Image = image.ImageWithRenderingMode(UIKit.UIImageRenderingMode.AlwaysTemplate);
#endif
    }
}

/// <summary>Scale factors (the real app's w, h, r from a 375 x 812 design) and small control builders.</summary>
public static class Ui
{
    public static double Width = 375;
    public static double W = 1;
    public static double H = 1;
    public static double R = 1;

    public static void Measure(double width, double height)
    {
        Width = width;
        W = width / 375;
        H = Math.Max(height, 700) / 812;
        R = Math.Min(W, H);
    }

    public static Label Text(
        string text,
        double size,
        string face = "Regular",
        Color? color = null,
        TextAlignment align = TextAlignment.Start
    ) =>
        new()
        {
            Text = text,
            FontSize = size,
            FontFamily = face,
            TextColor = color ?? Theme.Ink,
            HorizontalTextAlignment = align,
            VerticalTextAlignment = TextAlignment.Center,
        };

    /// <summary>A MaterialIcons glyph centred in a box, like the real app's icon buttons.</summary>
    public static Label Glyph(
        string glyph,
        double size,
        double width,
        double height,
        Color? color = null
    )
    {
        var label = Text(glyph, size, "Icons", color, TextAlignment.Center);
        label.WidthRequest = width;
        label.HeightRequest = height;
        return label;
    }

    /// <summary>Raw app assets keep their Shared paths: bundle files on iOS, APK assets on Android.</summary>
    public static ImageSource Source(string asset) =>
#if ANDROID
        ImageSource.FromFile("file:///android_asset/" + asset);
#else
        ImageSource.FromFile(asset);
#endif

    public static Image Img(
        string asset,
        double width,
        double height,
        Aspect aspect = Aspect.AspectFit,
        double radius = 0,
        Color? tint = null
    )
    {
        var image = tint is null ? new Image() : new TintImage { Tint = tint };
        image.Source = Source(asset);
        image.Aspect = aspect;
        image.WidthRequest = width;
        image.HeightRequest = height;
        image.HorizontalOptions = LayoutOptions.Center;
        image.VerticalOptions = LayoutOptions.Center;
        if (radius > 0)
            image.Clip = new RoundRectangleGeometry(radius, new Rect(0, 0, width, height));
        return image;
    }

    /// <summary>A rounded, filled box around one child.</summary>
    public static Border Box(
        View? content,
        Color? background = null,
        double radius = 0,
        Thickness padding = default
    ) =>
        new()
        {
            Content = content,
            BackgroundColor = background ?? Colors.Transparent,
            StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = radius },
            Padding = padding,
        };

    public static BoxView Gap(double size) =>
        new()
        {
            WidthRequest = size,
            HeightRequest = size,
            Color = Colors.Transparent,
        };

    public static HorizontalStackLayout Row(double spacing, params View[] children)
    {
        var row = new HorizontalStackLayout
        {
            Spacing = spacing,
            HorizontalOptions = LayoutOptions.Center,
            VerticalOptions = LayoutOptions.Center,
        };
        foreach (var child in children)
        {
            child.VerticalOptions = LayoutOptions.Center;
            row.Add(child);
        }
        return row;
    }

    public static void Place(AbsoluteLayout layout, View view, Rect bounds)
    {
        AbsoluteLayout.SetLayoutBounds(view, bounds);
        layout.Add(view);
    }

    public static T OnTap<T>(T view, Action action)
        where T : View
    {
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => action();
        view.GestureRecognizers.Add(tap);
        return view;
    }

    /// <summary>HomeScreen.Initials: a round avatar with up to two initials.</summary>
    public static Border Avatar(
        string name,
        double size,
        Color? fill = null,
        Color? textColor = null
    )
    {
        var avatar = Box(
            Text(
                SliceData.Initials(name),
                size * 0.36,
                "Bold",
                textColor ?? Colors.White,
                TextAlignment.Center
            ),
            fill ?? Theme.Ink,
            size / 2
        );
        avatar.WidthRequest = avatar.HeightRequest = size;
        avatar.VerticalOptions = LayoutOptions.Center;
        return avatar;
    }

    /// <summary>
    /// Sets a page up the way FniChrome.SafeArea does: the background runs edge to edge, the content stays
    /// inside the safe area and above the keyboard. Returns the edge-to-edge root, where overlays go.
    /// </summary>
    public static Grid Root(ContentPage page, Color background, View content)
    {
        NavigationPage.SetHasNavigationBar(page, false);
        page.BackgroundColor = background;
        page.SafeAreaEdges = SafeAreaEdges.None;
        var root = new Grid { SafeAreaEdges = SafeAreaEdges.None };
        root.Add(new Grid { SafeAreaEdges = SafeAreaEdges.All, Children = { content } });
        page.Content = root;
        return root;
    }

    public static Page CurrentPage =>
        ((NavigationPage)Application.Current!.Windows[0].Page!).CurrentPage;

    public static Task Push(Page page) => CurrentPage.Navigation.PushAsync(page);

    public static void Pop() => _ = CurrentPage.Navigation.PopAsync();

    /// <summary>The one toast for everything the seven screens link to but the comparison leaves out.</summary>
    public static void NotInDemo(AppState state) => Toast(SliceData.NotInDemo(state.Lang));

    /// <summary>A pill 120 pt above the bottom edge of the current page, shown for two seconds.</summary>
    public static async void Toast(string text)
    {
        if (CurrentPage is not ContentPage { Content: Grid root })
            return;
        var toast = Box(
            Text(text, 14, "Medium", Colors.White, TextAlignment.Center),
            Color.FromRgb(0x32, 0x32, 0x32),
            22,
            new Thickness(20, 12)
        );
        toast.HorizontalOptions = LayoutOptions.Center;
        toast.VerticalOptions = LayoutOptions.End;
        toast.Margin = new Thickness(24, 0, 24, 120);
        toast.InputTransparent = true;
        Grid.SetRowSpan(toast, Math.Max(1, root.RowDefinitions.Count));
        root.Add(toast);
        await Task.Delay(2000);
        root.Remove(toast);
    }

    /// <summary>Height of the system area under the content (home indicator, navigation bar), in points.</summary>
    public static double BottomInset(VisualElement element)
    {
#if IOS
        return (element.Handler?.PlatformView as UIKit.UIView)?.Window?.SafeAreaInsets.Bottom ?? 0;
#elif ANDROID
        // Only the part of the system bar that the page really runs under counts.
        if (
            element.Handler?.PlatformView is not Android.Views.View view
            || view.RootWindowInsets is not { } insets
        )
            return 0;
        var location = new int[2];
        view.GetLocationInWindow(location);
        var below = view.RootView!.Height - (location[1] + view.Height);
        var bar = insets.GetInsets(Android.Views.WindowInsets.Type.SystemBars()).Bottom;
        return Math.Max(0, bar - below) / view.Resources!.DisplayMetrics!.Density;
#else
        return 0;
#endif
    }
}
