using Microsoft.UI.Xaml.Markup;

namespace FniSlice.Uno.Services;

/// <summary>{ui:V H=56}: a length the real screens scale by screen height (see App.VScale).</summary>
[MarkupExtensionReturnType(ReturnType = typeof(double))]
public sealed class V : MarkupExtension
{
    public double H { get; set; }

    protected override object ProvideValue() => H * App.VScale;
}

/// <summary>{ui:Px P=56}: a length in device points, which the real screens do not scale.</summary>
[MarkupExtensionReturnType(ReturnType = typeof(double))]
public sealed class Px : MarkupExtension
{
    public double P { get; set; }

    protected override object ProvideValue() => App.Px(P);
}
