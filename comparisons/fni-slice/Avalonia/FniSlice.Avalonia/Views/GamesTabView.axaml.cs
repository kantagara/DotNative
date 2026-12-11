using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using FniSlice.Avalonia.Services;
using FniSlice.Avalonia.ViewModels;

namespace FniSlice.Avalonia.Views;

public partial class GamesTabView : UserControl
{
    private bool benchStarted;

    public GamesTabView()
    {
        AvaloniaXamlLoader.Load(this);
        Loaded += (_, _) => StartBenchWhenReady();
    }

    /// <summary>Scroll benchmark (FNI_BENCH=scroll): once the all-games list has content, scroll it through ScrollBench.</summary>
    private void StartBenchWhenReady()
    {
        if (
            benchStarted
            || !AppServices.ScrollBenchRequested
            || AppServices.RunScrollBench is not { } run
        )
            return;
        if (DataContext is not GamesTabViewModel { Mine: false })
            return;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000) };
        timer.Tick += (_, _) =>
        {
            var list = this.FindControl<ListBox>("GamesList")!;
            if (
                benchStarted
                || list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault()
                    is not { } scroll
            )
                return;
            benchStarted = true;
            timer.Stop();
            // ScrollBench counts in screen points; the list is laid out in design units (points / Scale.R).
            var maxOffset = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height) * Scale.R;
            run(offset => scroll.Offset = new Vector(0, offset / Scale.R), maxOffset);
        };
        timer.Start();
    }
}
