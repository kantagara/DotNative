using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using FniSlice.Avalonia.ViewModels;

namespace FniSlice.Avalonia.Views;

public partial class ChatRoomView : UserControl
{
    private readonly ListBox list;

    public ChatRoomView()
    {
        AvaloniaXamlLoader.Load(this);
        list = this.FindControl<ListBox>("MessageList")!;
        DataContextChanged += (_, _) =>
        {
            if (DataContext is ChatRoomViewModel room)
                room.MessageAdded += ScrollToNewest;
        };
        // On opening, and again when the keyboard changes the list's height.
        list.SizeChanged += (_, _) => ScrollToNewest();
    }

    private void ScrollToNewest() =>
        Dispatcher.UIThread.Post(() =>
        {
            if (list.ItemCount > 0)
                list.ScrollIntoView(list.ItemCount - 1);
        });
}
