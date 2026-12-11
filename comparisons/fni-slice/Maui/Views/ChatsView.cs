using System.Collections.ObjectModel;
using FniSlice.Maui.Services;
using FniSlice.Shared;
using Microsoft.Maui.Controls.Shapes;

namespace FniSlice.Maui.Views;

/// <summary>Chats tab (HomeChats.cs): search by room name; a row opens the chat room.</summary>
public sealed class ChatsView : Grid
{
    private readonly CollectionView _list;
    private readonly Entry _search;

    public ChatsView(AppState state)
    {
        var (w, h, r) = (Ui.W, Ui.H, Ui.R);
        Padding = new Thickness(16 * w, 16 * h, 16 * w, 16 * h);
        RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        RowDefinitions.Add(new RowDefinition(GridLength.Star));

        var header = new Grid
        {
            ColumnDefinitions = { new(GridLength.Star), new(GridLength.Auto) },
            Margin = new Thickness(0, 0, 0, 36 * h),
        };
        header.Add(Ui.Text(state.T("chats"), 32 * w, "Bold"));
        header.Add(Ui.OnTap(Ui.Glyph("+", 24 * r, 48 * r, 48 * r), () => Ui.NotInDemo(state)), 1);

        _search = new Entry
        {
            Placeholder = state.T("search"),
            PlaceholderColor = Theme.Muted,
            FontFamily = "Regular",
            FontSize = 16 * r,
            TextColor = Theme.Ink,
            BackgroundColor = Colors.Transparent,
            Margin = new Thickness(16 * r, 0),
            HeightRequest = 48 * h,
        };
        var icon = Ui.Box(
            Ui.Glyph("", 24 * r, 48 * w, 48 * h, Colors.White),
            Color.FromRgb(38, 38, 38),
            14 * r
        );
        var searchRow = new Grid { ColumnDefinitions = { new(GridLength.Star), new(48 * w) } };
        searchRow.Add(_search);
        searchRow.Add(icon, 1);
        var search = Ui.Box(
            searchRow,
            Theme.Dark ? Color.FromRgb(37, 37, 37) : Color.FromRgb(233, 233, 233),
            16 * r,
            2 * r
        );
        search.Margin = new Thickness(0, 0, 0, 36 * h);

        this.Add(new VerticalStackLayout { Children = { header, search } });

        _list = new CollectionView
        {
            SelectionMode = SelectionMode.None,
            ItemTemplate = new DataTemplate(() => new ChatRow(state)),
        };
        this.Add(_list, 0, 1);

        _search.TextChanged += (_, _) => Refresh();
        // Coming back from a room shows its new last message and order.
        Loaded += (_, _) => Refresh();
        SliceStore.Changed += () => Dispatcher.Dispatch(Refresh);
        Refresh();
    }

    private void Refresh()
    {
        _list.ItemsSource = SliceStore.Chats(_search.Text ?? "");
    }
}

/// <summary>One room in the list: initials, name, time and the last message (ChatRoomRow).</summary>
public sealed class ChatRow : ContentView
{
    private readonly Label _initials,
        _name,
        _time,
        _last;

    public ChatRow(AppState state)
    {
        var r = Ui.R;
        var avatar = Ui.Avatar("", 40 * r);
        _initials = (Label)avatar.Content!;
        _name = Ui.Text("", 16 * r, "Bold");
        _name.LineBreakMode = LineBreakMode.TailTruncation;
        _time = Ui.Text("", 12 * r, color: Theme.Muted);
        _last = Ui.Text("", 14 * r, color: Theme.Muted);
        _last.LineBreakMode = LineBreakMode.TailTruncation;

        var row = new Grid
        {
            ColumnDefinitions =
            {
                new(GridLength.Auto),
                new(GridLength.Star),
                new(GridLength.Auto),
            },
            RowDefinitions = { new(GridLength.Auto), new(GridLength.Auto) },
            ColumnSpacing = 12 * r,
            RowSpacing = 4 * r,
            Padding = new Thickness(0, 12 * r),
            Margin = new Thickness(0, 0, 0, 4 * r),
            BackgroundColor = Colors.Transparent,
        };
        row.Add(avatar);
        Grid.SetRowSpan(avatar, 2);
        row.Add(_name, 1);
        row.Add(_time, 2);
        row.Add(_last, 1, 1);
        Grid.SetColumnSpan(_last, 2);
        Content = Ui.OnTap(
            row,
            () =>
            {
                if (BindingContext is Chat chat)
                    _ = Ui.Push(new ChatRoomPage(state, chat));
            }
        );
    }

    protected override void OnBindingContextChanged()
    {
        base.OnBindingContextChanged();
        if (BindingContext is not Chat chat)
            return;
        _initials.Text = SliceData.Initials(chat.Name);
        _name.Text = chat.Name;
        _time.Text = FniFormat.ChatTime(chat.LastMessage.SentAt);
        _last.Text = chat.LastMessage.Text;
    }
}

/// <summary>Chat room: header, messages scrolled to the newest, composer that appends messages.</summary>
public sealed class ChatRoomPage : ContentPage
{
    private readonly AppState _state;
    private readonly Chat _chat;
    private readonly ObservableCollection<ChatMessage> _messages;
    private readonly CollectionView _list;
    private readonly Editor _draft;

    public ChatRoomPage(AppState state, Chat chat)
    {
        _state = state;
        _chat = chat;
        _messages = new ObservableCollection<ChatMessage>(SliceStore.Messages(chat));
        var (w, h, r) = (Ui.W, Ui.H, Ui.R);

        var name = Ui.Text(chat.Name, 22 * w, "Medium");
        name.LineBreakMode = LineBreakMode.TailTruncation;
        var header = new Grid
        {
            ColumnDefinitions =
            {
                new(GridLength.Auto),
                new(GridLength.Auto),
                new(GridLength.Star),
                new(GridLength.Auto),
            },
            ColumnSpacing = 12 * w,
            HeightRequest = 56 * h,
        };
        header.Add(Ui.OnTap(Ui.Glyph("", 24 * r, 48 * r, 48 * r), Ui.Pop));
        // A group room has no avatar and gets the info icon on the right (HomeChats.cs).
        if (chat.IsGroup)
            header.Add(
                Ui.OnTap(Ui.Glyph("\uf00d", 24 * r, 48 * r, 48 * r), () => Ui.NotInDemo(state)),
                3
            );
        else
            header.Add(Ui.Avatar(chat.Name, 40 * r), 1);
        header.Add(name, 2);

        _list = new CollectionView
        {
            SelectionMode = SelectionMode.None,
            ItemSizingStrategy = ItemSizingStrategy.MeasureAllItems,
            ItemsUpdatingScrollMode = ItemsUpdatingScrollMode.KeepLastItemInView,
            ItemsSource = _messages,
            ItemTemplate = new MessageTemplates(),
        };

        _draft = new Editor
        {
            Placeholder = state.T("chatMessageHint"),
            PlaceholderColor = Theme.Muted,
            FontFamily = "Regular",
            FontSize = 16 * w,
            TextColor = Theme.Ink,
            BackgroundColor = Colors.Transparent,
            AutoSize = EditorAutoSizeOption.Disabled,
        };
        var field = Ui.Box(_draft, Theme.Card(false), 16 * r, 12 * r);
        field.HeightRequest = 52 * r;
        var composerRow = new Grid
        {
            ColumnDefinitions = { new(GridLength.Star), new(48 * r) },
            ColumnSpacing = 8 * r,
        };
        composerRow.Add(field);
        composerRow.Add(Ui.OnTap(Ui.Glyph("", 24 * r, 48 * r, 52 * r), Send), 1);
        var composer = Ui.Box(composerRow, Theme.Card(false), 24 * r, new Thickness(12 * w, 8 * h));

        var page = new Grid
        {
            RowDefinitions = { new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto) },
            RowSpacing = 12 * r,
            Padding = new Thickness(16 * w, 0, 16 * w, 16 * h),
        };
        page.Add(header);
        page.Add(_list, 0, 1);
        page.Add(composer, 0, 2);
        Ui.Root(this, Theme.Background, page);
        _list.SizeChanged += (_, _) => Dispatcher.Dispatch(() => ScrollToEnd());
    }

    /// <summary>Newest message in view: on open, after a send and when the keyboard resizes the list.</summary>
    private void ScrollToEnd(bool animate = false)
    {
        if (_messages.Count > 0)
            _list.ScrollTo(_messages.Count - 1, position: ScrollToPosition.End, animate: animate);
    }

    private void Send()
    {
        var text = _draft.Text?.Trim();
        if (string.IsNullOrEmpty(text))
            return;
        _messages.Add(SliceStore.Send(_chat, text));
        _draft.Text = "";
        ScrollToEnd(true);
    }

    /// <summary>Incoming: avatar and a surface bubble on the left. Outgoing: a primary bubble on the right (MessageBubble).</summary>
    private sealed class MessageTemplates : DataTemplateSelector
    {
        private readonly DataTemplate _incoming = new(() => new Bubble(false));
        private readonly DataTemplate _outgoing = new(() => new Bubble(true));

        protected override DataTemplate OnSelectTemplate(object item, BindableObject container) =>
            item is ChatMessage message && message.Author == SliceData.Me ? _outgoing : _incoming;
    }

    private sealed class Bubble : ContentView
    {
        private readonly Label _text;
        private readonly Label? _initials;

        public Bubble(bool mine)
        {
            var (w, h, r) = (Ui.W, Ui.H, Ui.R);
            _text = Ui.Text("", 16 * w, color: mine ? Colors.White : Theme.Ink);
            _text.LineBreakMode = LineBreakMode.WordWrap;
            _text.MaximumWidthRequest = 264 * w;
            var bubble = new Border
            {
                Content = _text,
                BackgroundColor = mine ? Theme.Primary : Theme.Surface,
                StrokeThickness = 0,
                StrokeShape = new RoundRectangle { CornerRadius = 24 * r },
                Padding = new Thickness((mine ? 24 : 18) * w, 12 * h, (mine ? 18 : 24) * w, 12 * h),
                VerticalOptions = LayoutOptions.Center,
            };
            var row = new HorizontalStackLayout
            {
                Spacing = 8 * w,
                HorizontalOptions = mine ? LayoutOptions.End : LayoutOptions.Start,
            };
            if (!mine)
            {
                var avatar = Ui.Avatar("", 32 * r);
                _initials = (Label)avatar.Content!;
                row.Add(avatar);
            }
            row.Add(bubble);
            Padding = new Thickness(0, 4 * h);
            Content = row;
        }

        protected override void OnBindingContextChanged()
        {
            base.OnBindingContextChanged();
            if (BindingContext is not ChatMessage message)
                return;
            _text.Text = message.Text;
            _initials?.Text = SliceData.Initials(message.Author);
        }
    }
}
