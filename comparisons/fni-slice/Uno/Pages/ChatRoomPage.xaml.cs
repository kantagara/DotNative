using System.Collections.ObjectModel;
using FniSlice.Shared;
using FniSlice.Uno.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace FniSlice.Uno.Pages;

public sealed partial class ChatRoomPage : Page
{
    private readonly ObservableCollection<MessageItem> messages = [];
    private Chat chat = null!;

    public ChatRoomPage()
    {
        InitializeComponent();
        MessagesList.ItemsSource = messages;
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        chat = (Chat)e.Parameter;
        HeaderName.Text = chat.Name;
        HeaderInitials.Text = chat.Initials;
        messages.Clear();
        foreach (var message in SliceData.Messages(chat))
            messages.Add(new MessageItem(message));
        ScrollToNewest();
    }

    private void ScrollToNewest()
    {
        if (messages.Count > 0)
            MessagesList.ScrollIntoView(messages[^1]);
    }

    private void OnBack(object sender, RoutedEventArgs e) => App.RootFrame.GoBack();

    private void OnSend(object sender, RoutedEventArgs e)
    {
        var text = ComposerBox.Text.Trim();
        if (text.Length == 0)
            return;
        var item = new MessageItem(new ChatMessage(SliceData.Me, text, DateTime.Now));
        messages.Add(item);
        ComposerBox.Text = string.Empty;
        ScrollToNewest();
    }
}
