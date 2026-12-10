using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using FniSlice.Avalonia.ViewModels;

namespace FniSlice.Avalonia.Views;

public partial class ChatsTabView : UserControl
{
    public ChatsTabView()
    {
        AvaloniaXamlLoader.Load(this);
    }

    /// <summary>A tap on a row opens its chat room.</summary>
    private void OnRowSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count > 0 && e.AddedItems[0] is ChatRowViewModel row)
            row.Open.Execute(null);
        if (sender is ListBox list)
            list.SelectedItem = null;
    }
}
