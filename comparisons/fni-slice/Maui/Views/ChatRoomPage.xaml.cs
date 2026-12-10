using System.Collections.ObjectModel;
using FniSlice.Maui.Services;
using FniSlice.Shared;

namespace FniSlice.Maui.Views;

/// <summary>One message in the room. Outgoing when the author is the signed-in user.</summary>
public sealed record MessageRow(string Text, bool Outgoing, string Initials);

/// <summary>Picks the incoming (avatar + bubble) or outgoing (right-aligned bubble) template.</summary>
public sealed class MessageTemplateSelector : DataTemplateSelector
{
	public DataTemplate? Incoming { get; set; }
	public DataTemplate? Outgoing { get; set; }

	protected override DataTemplate? OnSelectTemplate(object item, BindableObject container) =>
		item is MessageRow { Outgoing: true } ? Outgoing : Incoming;
}

/// <summary>Chat room: header, messages scrolled to the newest, composer that appends messages.</summary>
public partial class ChatRoomPage : ContentPage
{
	private readonly AppState _state;
	private readonly Chat _chat;
	private readonly ObservableCollection<MessageRow> _rows = new();

	public ChatRoomPage(AppState state, Chat chat)
	{
		InitializeComponent();
		NavigationPage.SetHasNavigationBar(this, false);
		_state = state;
		_chat = chat;

		HeaderInitials.Text = chat.Initials;
		HeaderName.Text = chat.Name;

		foreach (var message in state.MessagesFor(chat))
			_rows.Add(ToRow(message));
		Messages.ItemsSource = _rows;

		Ui.OnTap(BackIcon, () => _ = Navigation.PopAsync());
		Ui.OnTap(SendButton, Send);
		Composer.Completed += (_, _) => Send();
	}

	protected override void OnAppearing()
	{
		base.OnAppearing();
		ScrollToNewest(animate: false);
	}

	private MessageRow ToRow(ChatMessage message) =>
		new(message.Text, message.Author == SliceData.Me, _chat.Initials);

	private void ScrollToNewest(bool animate)
	{
		if (_rows.Count > 0)
			Messages.ScrollTo(_rows[^1], position: ScrollToPosition.End, animate: animate);
	}

	private void Send()
	{
		var text = Composer.Text?.Trim();
		if (string.IsNullOrEmpty(text))
			return;
		var message = new ChatMessage(SliceData.Me, text, DateTime.Now);
		_state.MessagesFor(_chat).Add(message);
		_rows.Add(ToRow(message));
		Composer.Text = "";
		ScrollToNewest(animate: true);
	}
}
