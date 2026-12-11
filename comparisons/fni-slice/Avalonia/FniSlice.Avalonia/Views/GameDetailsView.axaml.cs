using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace FniSlice.Avalonia.Views;

public partial class GameDetailsView : UserControl
{
    public GameDetailsView()
    {
        AvaloniaXamlLoader.Load(this);
        var map = this.FindControl<Border>("MapBox")!;
        // The real screen's top box: as wide as the page inside its 16 padding, 1.2 times wider than high.
        SizeChanged += (_, e) => map.Height = Math.Max(0, e.NewSize.Width - 32) / 1.2;
    }
}
