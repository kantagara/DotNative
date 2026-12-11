using Avalonia;

namespace FniSlice.Avalonia.Services;

/// <summary>
/// The real app scales every size by w = width / 375, h = max(height, 700) / 812 or r = min(w, h).
/// Here the whole UI is drawn inside one transform of r, so a plain number in XAML means "times r";
/// {s:W n} and {s:H n} give the sizes the real app multiplies by w or h, {s:Px n} a size it does not scale.
/// </summary>
public static class Scale
{
    public static double R { get; private set; } = 1;

    public static double W { get; private set; } = 1;

    public static double H { get; private set; } = 1;

    public static void Set(double width, double height)
    {
        var w = width / 375;
        var h = Math.Max(height, 700) / 812;
        R = Math.Min(w, h);
        W = w / R;
        H = h / R;
    }
}

public sealed class WExtension(double value)
{
    public double ProvideValue() => value * Scale.W;
}

public sealed class HExtension(double value)
{
    public double ProvideValue() => value * Scale.H;
}

public sealed class PxExtension(double value)
{
    public double ProvideValue() => value / Scale.R;
}

/// <summary>A margin or padding: horizontal parts times w, vertical parts times h.</summary>
public sealed class PadExtension(double left, double top, double right, double bottom)
{
    public PadExtension(double horizontal, double vertical)
        : this(horizontal, vertical, horizontal, vertical) { }

    public Thickness ProvideValue() =>
        new(left * Scale.W, top * Scale.H, right * Scale.W, bottom * Scale.H);
}

/// <summary>A margin, padding or border the real app does not scale.</summary>
public sealed class PxPadExtension(double left, double top, double right, double bottom)
{
    public PxPadExtension(double horizontal, double vertical)
        : this(horizontal, vertical, horizontal, vertical) { }

    public Thickness ProvideValue() =>
        new(left / Scale.R, top / Scale.R, right / Scale.R, bottom / Scale.R);
}
