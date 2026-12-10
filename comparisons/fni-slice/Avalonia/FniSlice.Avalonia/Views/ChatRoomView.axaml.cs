using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using FniSlice.Avalonia.ViewModels;

namespace FniSlice.Avalonia.Views;

public partial class ChatRoomView : UserControl
{
    private ChatRoomViewModel? vm;

    public ChatRoomView()
    {
        AvaloniaXamlLoader.Load(this);
        DataContextChanged += (_, _) =>
        {
            if (vm is not null)
                vm.MessageAdded -= ScrollToNewest;
            vm = DataContext as ChatRoomViewModel;
            if (vm is not null)
            {
                vm.MessageAdded += ScrollToNewest;
                Dispatcher.UIThread.Post(ScrollToNewest);
            }
        };
        this.FindControl<TextBox>("Composer")!.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && vm is not null)
            {
                vm.Send.Execute(null);
                e.Handled = true;
            }
        };
    }

    private void ScrollToNewest()
    {
        if (vm is not null && vm.Messages.Count > 0)
            this.FindControl<ListBox>("MessageList")?.ScrollIntoView(vm.Messages[^1]);
    }
}
