using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace FniSlice.Avalonia.Services;

/// <summary>
/// A Shared PNG drawn to fit its box, in its own colours or, when Tint is set, in one colour.
/// (Avalonia's Image has no tint.)
/// </summary>
public sealed class Icon : Control
{
    public static readonly StyledProperty<string?> SourceProperty = AvaloniaProperty.Register<
        Icon,
        string?
    >(nameof(Source));

    public static readonly StyledProperty<IBrush?> TintProperty = AvaloniaProperty.Register<
        Icon,
        IBrush?
    >(nameof(Tint));

    static Icon() => AffectsRender<Icon>(SourceProperty, TintProperty);

    /// <summary>Path below Assets, e.g. "icons/arrow_right.png".</summary>
    public string? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public IBrush? Tint
    {
        get => GetValue(TintProperty);
        set => SetValue(TintProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        if (Source is not { } path)
            return;
        IImage image = Tint is ISolidColorBrush tint
            ? AppAssets.Tinted(path, tint.Color)
            : AppAssets.Load(path);
        var fit = Math.Min(Bounds.Width / image.Size.Width, Bounds.Height / image.Size.Height);
        var size = image.Size * fit;
        context.DrawImage(
            image,
            new Rect(image.Size),
            new Rect(
                (Bounds.Width - size.Width) / 2,
                (Bounds.Height - size.Height) / 2,
                size.Width,
                size.Height
            )
        );
    }
}
