using DotNative;

namespace SharedCoreDemo;

public sealed class App : Component, IDisposable
{
    private static readonly Color Ink = new(25, 46, 53),
        Muted = new(86, 109, 117),
        Sea = new(0, 103, 98),
        Foam = new(218, 241, 235),
        Mist = new(242, 246, 246),
        Rust = new(172, 63, 35);
    private static readonly Color[] Tints =
    [
        new(255, 214, 174),
        new(200, 222, 253),
        new(233, 218, 251),
        new(252, 213, 220),
        new(199, 234, 220),
    ];
    private readonly State<string> draft = new(""),
        search = new(""),
        error = new("");
    private readonly State<Screen?> screen = new(null);
    private Bubble[] bubbles = [];
    private readonly ScrollController scroll = new();
    private readonly Core? core;
    private readonly UiProbe? probe;

    public App(IUiDispatcher dispatcher)
    {
        try
        {
            core = new Core(dispatcher.Post, Refresh);
            core.Select(0);
            if (
                OperatingSystem.IsWindows()
                && Environment.GetEnvironmentVariable("COVE_MEASURE") == "1"
            )
                probe = new UiProbe(dispatcher, core);
            Refresh();
        }
        catch (Exception e)
            when (e
                    is DllNotFoundException
                        or EntryPointNotFoundException
                        or BadImageFormatException
                        or InvalidOperationException
            )
        {
            probe?.Dispose();
            core?.Dispose();
            error.Value = "Cannot start Cove. Check the native library and restart.";
        }
    }

    private void Refresh()
    {
        var next = core!.Read();
        var old = screen.Value;
        bubbles = Bubble.Reconcile(old, bubbles, next);
        screen.Value = next;
        if (next.Selected != old?.Selected || next.Total != old.Total)
            scroll.JumpTo(100000);
    }

    public void Dispose()
    {
        probe?.Dispose();
        core?.Dispose();
    }

    private void Open(int id)
    {
        if (id == screen.Value?.Selected)
            return;
        core!.Select(id);
        draft.Value = error.Value = "";
    }

    private void Send(string text)
    {
        error.Value = core!.Send(text) switch
        {
            0 => "",
            2 => "You’re offline. Try again when connected.",
            3 => "Write a message first.",
            4 => "Keep your message to 280 characters or fewer.",
            _ => "Couldn’t send this message.",
        };
        if (error.Value.Length == 0)
            draft.Value = "";
    }

    private static Text Label(string text, int size, Color color, bool bold = false) =>
        new Text(text).FontSize(size).TextColor(color).Bold(bold);

    private static HStack Row(params Element[] children) =>
        new HStack(children).Spacing(10).CrossAlignment(CrossAxisAlignment.Center);

    private static VStack Avatar(int id, string name) =>
        new VStack(Label(string.Concat(name.Split(' ').Select(p => p[0])), 14, Ink, true))
            .Width(42)
            .Height(42)
            .CornerRadius(21)
            .BackgroundColor(Tints[id % Tints.Length])
            .MainAlignment(MainAxisAlignment.Center)
            .CrossAlignment(CrossAxisAlignment.Center);

    private static Element Status(uint state) =>
        Row(
                new VStack()
                    .Width(9)
                    .Height(9)
                    .CornerRadius(5)
                    .BackgroundColor(state == 1 ? new Color(15, 157, 115) : Rust),
                Label(
                    state switch
                    {
                        0 => "Connecting…",
                        1 => "Online",
                        _ => "Offline",
                    },
                    13,
                    state == 1 ? Sea : Rust,
                    true
                )
            )
            .Spacing(6);

    private VStack Inbox(Screen s)
    {
        var rows = s
            .Chats.Select(c =>
                (Element)
                    Row(
                            Avatar(c.Id, c.Name),
                            new VStack(
                                Label(c.Name, 16, Ink, true),
                                Label(c.Preview, 13, Muted).MaxLines(1)
                            )
                                .Spacing(5)
                                .Grow()
                                .Shrink()
                                .FlexBasis(0)
                                .MinWidth(0),
                            c.Unread == 0
                                ? new VStack()
                                : Label(c.Unread.ToString(), 12, Color.White, true)
                                    .Padding(8, 4)
                                    .BackgroundColor(Sea)
                                    .CornerRadius(12),
                            // Use a native button over the entire row for keyboard and pointer activation.
                            new Button(c.Name, () => Open(c.Id))
                                .Position(PositionMode.Absolute)
                                .Left(0)
                                .Top(0)
                                .WidthPercent(100)
                                .HeightPercent(100)
                                .Opacity(.02f)
                                .BackgroundColor(Color.Transparent)
                                .TextColor(Color.Transparent)
                        )
                        .Padding(12, 15)
                        .CornerRadius(16)
                        .BackgroundColor(c.Id == s.Selected ? Foam : Color.White)
                        .WithKey($"chat-{c.Id}")
            )
            .ToArray();
        return new VStack(
            Row(Label("Cove", 32, Sea, true), new Spacer(), Status(s.Connection)).Padding(8, 6),
            new TextField(
                search.Value,
                value =>
                {
                    search.Value = value;
                    core!.Filter(value);
                }
            )
            {
                Placeholder = "Find a conversation",
                Input = new() { PlaceholderColor = Muted, Action = TextInputAction.Search },
            }
                .FontSize(15)
                .Height(44)
                .Padding(10, 2)
                .BackgroundColor(Mist)
                .TextColor(Ink)
                .CornerRadius(12)
                .WithKey("filter"),
            Label("MESSAGES", 12, Muted, true).Margin(10, 12, 0, 0),
            new ScrollView(
                rows.Length == 0
                    ? Label("No conversations found", 15, Muted).Padding(12)
                    : new VStack(rows).Spacing(4)
            )
                .Grow()
                .Shrink()
                .FlexBasis(0)
        ).Spacing(14).Padding(16, 22).BackgroundColor(Color.White);
    }

    internal sealed class Bubble(nuint ordinal, Message message) : Component
    {
        // The snapshot is a sliding tail of an append-only conversation.
        // Match by absolute position, even when several deliveries coalesce.
        internal static Bubble[] Reconcile(Screen? old, Bubble[] previous, Screen next)
        {
            var result = new Bubble[next.Messages.Length];
            var first = next.Total - (nuint)result.Length;
            var prior = (old?.Total ?? 0) - (nuint)previous.Length;
            for (int i = 0; i < result.Length; i++)
            {
                var position = first + (nuint)i;
                if (
                    old != null
                    && old.Selected == next.Selected
                    && position >= prior
                    && position < old.Total
                )
                {
                    int offset = (int)(position - prior);
                    if (old.Messages[offset] == next.Messages[i])
                    {
                        result[i] = previous[offset];
                        continue;
                    }
                }
                result[i] = new Bubble(position, next.Messages[i]);
            }
            return result;
        }

        public override Element Build(BuildContext context)
        {
            float width = context.Get<ViewportSize>().Width;
            if (width >= 740)
                width -= 322;
            return new HStack(
                new VStack(Label(message.Body, 16, message.Mine ? Color.White : Ink))
                    .Padding(17, 13)
                    .MaxWidth(Math.Max(130, Math.Min(490, width * .76f)))
                    .CornerRadius(18)
                    .BackgroundColor(message.Mine ? Sea : Color.White)
            )
                .MainAlignment(message.Mine ? MainAxisAlignment.End : MainAxisAlignment.Start)
                .WithKey($"message-{ordinal}");
        }
    }

    private VStack Detail(Screen s, bool wide)
    {
        var header = Row(
            wide
                ? Avatar(s.Selected, s.Title)
                : new Button("Back", () => Open(-1))
                    .TextColor(Sea)
                    .BackgroundColor(Foam)
                    .CornerRadius(12)
                    .Padding(12, 8),
            Label(s.Title, 19, Ink, true).Shrink(),
            new Spacer(),
            wide ? Label($"{s.Total} messages", 13, Muted) : Status(s.Connection)
        );
        var composer = Row(
                new TextField(
                    draft.Value,
                    value =>
                    {
                        draft.Value = value;
                        error.Value = "";
                    }
                )
                {
                    Placeholder = "Write a message…",
                    OnSubmitted = Send,
                    Input = new() { PlaceholderColor = Muted, Action = TextInputAction.Send },
                }
                    .Grow()
                    .Shrink()
                    .FlexBasis(0)
                    .Height(44)
                    .FontSize(16)
                    .TextColor(Ink)
                    .BackgroundColor(Color.White)
                    .Padding(8, 2)
                    .WithKey("composer"),
                new Button("Send", () => Send(draft.Value))
                    .FontSize(15)
                    .TextColor(Color.White)
                    .BackgroundColor(Sea)
                    .Padding(19, 12)
                    .CornerRadius(14)
                    .WithKey("send")
            )
            .Padding(8)
            .BackgroundColor(Color.White)
            .CornerRadius(20);
        return new VStack(
            header.Padding(6, 4),
            new ScrollView(new VStack(bubbles).Spacing(12).Padding(2, 12)) { Controller = scroll }
                .Grow()
                .Shrink()
                .FlexBasis(0)
                .MinHeight(0)
                .WithKey($"thread-{s.Selected}"),
            error.Value == "" ? new VStack() : Label(error.Value, 14, Rust),
            composer
        ).Spacing(10).Padding(wide ? 28 : 14, 22).BackgroundColor(Mist);
    }

    public override Element Build(BuildContext context)
    {
        var size = context.Get<ViewportSize>();
        var insets = context.Get<WindowInsets>();
        var s = screen.Value;
        if (s == null || s.Connection == 0)
            return new VStack(
                Label("Cove", 36, Sea, true),
                Label(s == null ? error.Value : "Connecting…", 16, s == null ? Rust : Muted)
            )
                .Spacing(12)
                .MainAlignment(MainAxisAlignment.Center)
                .CrossAlignment(CrossAxisAlignment.Center)
                .HeightPercent(100)
                .BackgroundColor(Mist);
        bool wide = size.Width >= 740;
        Element body =
            !wide && s.Selected >= 0 ? Detail(s, false).Grow()
            : !wide ? Inbox(s).Grow()
            : new HStack(
                Inbox(s).Width(322),
                s.Selected < 0
                    ? Label("Choose a conversation", 18, Muted).Padding(28)
                    : Detail(s, true).Grow().Shrink().FlexBasis(0)
            ).Grow();
        return new VStack(body)
            .HeightPercent(100)
            .BackgroundColor(Mist)
            .Padding(0, insets.Top, 0, Math.Max(insets.Keyboard, insets.Bottom));
    }
}
