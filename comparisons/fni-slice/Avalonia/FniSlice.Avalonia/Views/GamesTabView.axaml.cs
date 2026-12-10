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

    /// <summary>A tap on a card (not on its Sign up button) opens the details.</summary>
    private void OnCardSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count == 0 || DataContext is not GamesTabViewModel vm)
            return;
        if (e.AddedItems[0] is GameCardViewModel card)
            vm.OpenCard(card);
        if (sender is ListBox list)
            list.SelectedItem = null;
    }

    /// <summary>Scroll benchmark (FNI_BENCH=scroll): once the all-games list has content, scroll it through ScrollBench.</summary>
    private void StartBenchWhenReady()
    {
        if (benchStarted || !AppServices.ScrollBenchRequested || AppServices.RunScrollBench is null)
            return;
        if (DataContext is not GamesTabViewModel { Title: "Available games" })
            return;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000) };
        timer.Tick += (_, _) =>
        {
            if (benchStarted || this.FindControl<ListBox>("GamesList")!.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is not { } scroll
                || DataContext is not GamesTabViewModel vm || vm.Visible.Count == 0)
                return;
            benchStarted = true;
            timer.Stop();
            var maxOffset = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
            AppServices.RunScrollBench!(offset => scroll.Offset = new Vector(0, offset), maxOffset);
        };
        timer.Start();
    }
}
