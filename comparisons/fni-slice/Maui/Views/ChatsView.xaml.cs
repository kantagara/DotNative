using FniSlice.Maui.Services;
using FniSlice.Shared;

namespace FniSlice.Maui.Views;

/// <summary>One chat room in the list: initials, name, last message and time.</summary>
public sealed record ChatRow(Chat Chat)
{
	public string Initials => Chat.Initials;
	public string Name => Chat.Name;
	public string LastText => Chat.LastMessage.Text;
	public string Time => FniFormat.ChatTime(Chat.LastMessage.SentAt);
}

/// <summary>Chats tab: search by room name, rows open the chat room.</summary>
public partial class ChatsView : ContentView
{
	private readonly AppState _state;

	public ChatsView(AppState state)
	{
		InitializeComponent();
		_state = state;

		SearchEntry.TextChanged += (_, _) => Refresh();
		ChatList.SelectionChanged += OnSelectionChanged;
		Ui.OnTap(AddButton, () => Ui.Toast("Not part of this demo"));
		Refresh();
	}

	private void Refresh()
	{
		var query = SearchEntry.Text?.Trim() ?? "";
		var rows = Fixtures.Chats
			.Where(c => query.Length == 0 || c.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
			.Select(c => new ChatRow(c))
			.ToList();
		ChatList.ItemsSource = rows;
	}

	private async void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
	{
		if (e.CurrentSelection.FirstOrDefault() is not ChatRow row)
			return;
		ChatList.SelectedItem = null;
		await Ui.PushAsync(new ChatRoomPage(_state, row.Chat));
	}
}
