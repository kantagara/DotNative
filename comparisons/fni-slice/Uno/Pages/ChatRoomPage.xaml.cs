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
        MessageBox.PlaceholderText = L.Get("chatMessageHint");
        ApplyInsets();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        chat = (Chat)e.Parameter;
        HeaderInitials.Text = SliceData.Initials(chat.Name);
        HeaderName.Text = chat.Name;
        // A group room has no header avatar and an edit icon at the right instead.
        HeaderAvatar.Visibility = chat.IsGroup ? Visibility.Collapsed : Visibility.Visible;
        GroupButton.Visibility = chat.IsGroup ? Visibility.Visible : Visibility.Collapsed;
        HeaderName.MaxWidth = chat.IsGroup ? 223 : 231;
        foreach (var message in SliceStore.Messages(chat))
            messages.Add(new MessageItem(message));
        MessagesList.ItemsSource = messages;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        App.InsetsChanged += ApplyInsets;
        ScrollToEnd();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => App.InsetsChanged -= ApplyInsets;

    private void ApplyInsets()
    {
        Safe.Padding = new Thickness(16, App.Top, 16, Math.Max(App.Bottom, App.Keyboard));
        ScrollToEnd();
    }

    private void ScrollToEnd()
    {
        if (messages.Count > 0)
            DispatcherQueue.TryEnqueue(() => MessagesList.ScrollIntoView(messages[^1]));
    }

    private void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        SendButton.IsEnabled = MessageBox.Text.Trim().Length > 0;
        SendButton.Opacity = SendButton.IsEnabled ? 1 : .4;
    }

    private void OnSend(object sender, RoutedEventArgs e)
    {
        var text = MessageBox.Text.Trim();
        if (text.Length == 0)
            return;
        messages.Add(new MessageItem(SliceStore.Send(chat, text)));
        MessageBox.Text = "";
        ScrollToEnd();
    }

    private void OnGroup(object sender, RoutedEventArgs e) => App.NotInDemo();

    private void OnBack(object sender, RoutedEventArgs e) => App.RootFrame.GoBack();
}
